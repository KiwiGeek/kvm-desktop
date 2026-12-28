using System.Runtime.InteropServices;
using JetKVM.Desktop.Core;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;

namespace JetKVM.Desktop.Native;

internal static class MfRuntime
{
    private static readonly object Gate = new();
    private static bool _started;

    public const uint MfVersion = 0x00020070;
    public const int NeedMoreInput = unchecked((int)0xC00D6D72);
    public const int StreamChange = unchecked((int)0xC00D6D61);
    public const int NotAccepting = unchecked((int)0xC00D36B5);
    public const uint OutputProvidesSamples = 0x00000100;

    public static void EnsureStarted()
    {
        lock (Gate)
        {
            if (_started) return;
            PInvoke.MFStartup(MfVersion, 0).ThrowOnFailure();
            _started = true;
        }
    }

    public static unsafe List<IMFActivate> EnumerateDecoders(Guid subtype, bool hardware)
    {
        EnsureStarted();
        var input = new MFT_REGISTER_TYPE_INFO
        {
            guidMajorType = PInvoke.MFMediaType_Video,
            guidSubtype = subtype,
        };
        var flags = MFT_ENUM_FLAG.MFT_ENUM_FLAG_SYNCMFT
                    | MFT_ENUM_FLAG.MFT_ENUM_FLAG_ASYNCMFT
                    | MFT_ENUM_FLAG.MFT_ENUM_FLAG_SORTANDFILTER;
        if (hardware) flags |= MFT_ENUM_FLAG.MFT_ENUM_FLAG_HARDWARE;
        var hr = PInvoke.MFTEnumEx(PInvoke.MFT_CATEGORY_VIDEO_DECODER, flags, input, null, out var activatePtrs, out var count);
        if (!hr.Succeeded || count == 0 || activatePtrs == null)
            return [];

        var list = new List<IMFActivate>((int)count);
        try
        {
            for (uint i = 0; i < count; i++)
            {
                var ptr = activatePtrs[i];
                if (ptr == null) continue;
                var obj = Marshal.GetObjectForIUnknown((nint)(void*)ptr);
                if (obj is IMFActivate activate) list.Add(activate);
                ptr->Release();
            }
        }
        finally
        {
            PInvoke.CoTaskMemFree(activatePtrs);
        }
        return list;
    }

    public static IMFTransform? CreateDecoder(VideoCodec codec) => CreateDecoder(codec, gpu: null, out _, out _);

    public static IMFTransform? CreateDecoder(VideoCodec codec, out IMFActivate? owner)
        => CreateDecoder(codec, gpu: null, out owner, out _);

    public static IMFTransform? CreateDecoder(VideoCodec codec, D3dVideoDevice? gpu, out IMFActivate? owner, out bool hardware)
    {
        owner = null;
        hardware = false;
        var subtype = codec == VideoCodec.H265 ? PInvoke.MFVideoFormat_HEVC : PInvoke.MFVideoFormat_H264;
        var candidates = EnumerateDecoders(subtype, hardware: true)
            .Select(a => (Activate: a, Hardware: true))
            .Concat(EnumerateDecoders(subtype, hardware: false).Select(a => (Activate: a, Hardware: false)));
        foreach (var (activate, isHardware) in candidates)
        {
            var keep = false;
            try
            {
                unsafe
                {
                    var iid = typeof(IMFTransform).GUID;
                    activate.ActivateObject(&iid, out var punk);
                    if (punk == null) continue;
                    try
                    {
                        if (Marshal.GetObjectForIUnknown((nint)punk) is IMFTransform transform)
                        {
                            UnlockIfAsync(transform);
                            EnableLowLatency(transform);
                            if (isHardware && gpu?.DxgiManager != null && !BindDxgiManager(transform, gpu.DxgiManager))
                            {
                                Marshal.ReleaseComObject(transform);
                                continue;
                            }
                            // Keep the activate alive: ShutdownObject tears down the MFT we just created.
                            owner = activate;
                            keep = true;
                            hardware = isHardware;
                            var name = FriendlyName(activate);
                            Log.Info($"Using {codec} {(isHardware ? "hardware" : "software")} decoder{(name == null ? "" : $": {name}")}");
                            return transform;
                        }
                    }
                    finally
                    {
                        Marshal.Release((nint)punk);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Info($"Decoder activate failed for {codec}: {ex.Message}");
            }
            finally
            {
                if (!keep)
                {
                    try { activate.ShutdownObject(); } catch { /* optional */ }
                    Marshal.ReleaseComObject(activate);
                }
            }
        }
        return null;
    }

    private static bool BindDxgiManager(IMFTransform transform, IMFDXGIDeviceManager manager)
    {
        if (!IsD3D11Aware(transform))
        {
            Log.Info("Hardware decoder is not D3D11 aware; trying the next decoder");
            return false;
        }
        try
        {
            var punk = Marshal.GetIUnknownForObject(manager);
            try
            {
                transform.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_SET_D3D_MANAGER, (nuint)punk);
                Log.Info("Hardware decoder bound to the D3D11 device");
                return true;
            }
            finally
            {
                Marshal.Release(punk);
            }
        }
        catch (Exception ex)
        {
            Log.Info($"Hardware decoder D3D bind failed: {ex.Message}");
            return false;
        }
    }

    private static bool IsD3D11Aware(IMFTransform transform)
    {
        try
        {
            transform.GetAttributes(out var attrs);
            try
            {
                attrs.GetUINT32(PInvoke.MF_SA_D3D11_AWARE, out var aware);
                return aware != 0;
            }
            finally
            {
                Marshal.ReleaseComObject(attrs);
            }
        }
        catch
        {
            return false;
        }
    }

    private static unsafe string? FriendlyName(IMFActivate activate)
    {
        try
        {
            activate.GetAllocatedString(PInvoke.MFT_FRIENDLY_NAME_Attribute, out var value, out _);
            try { return value.ToString(); }
            finally { PInvoke.CoTaskMemFree(value.Value); }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Asynchronous MFTs refuse ProcessInput until this attribute is set. The Store HEVC decoder
    /// is often async; synchronous MFTs simply have no such attribute.
    /// </summary>
    private static void UnlockIfAsync(IMFTransform transform)
    {
        try
        {
            transform.GetAttributes(out var attrs);
            try
            {
                unsafe
                {
                    uint async = 0;
                    try
                    {
                        var asyncKey = PInvoke.MF_TRANSFORM_ASYNC;
                        attrs.GetUINT32(&asyncKey, out async);
                    }
                    catch (COMException)
                    {
                        return;
                    }
                    if (async == 0) return;
                    var unlockKey = PInvoke.MF_TRANSFORM_ASYNC_UNLOCK;
                    attrs.SetUINT32(&unlockKey, 1);
                    Log.Info("Unlocked asynchronous Media Foundation decoder");
                }
            }
            finally
            {
                Marshal.ReleaseComObject(attrs);
            }
        }
        catch (Exception ex)
        {
            Log.Info($"Decoder attribute query skipped: {ex.Message}");
        }
    }

    private static void EnableLowLatency(IMFTransform transform)
    {
        try
        {
            transform.GetAttributes(out var attrs);
            try
            {
                unsafe
                {
                    var key = PInvoke.MF_LOW_LATENCY;
                    attrs.SetUINT32(&key, 1);
                }
                Log.Info("Decoder low-latency mode enabled");
            }
            finally
            {
                Marshal.ReleaseComObject(attrs);
            }
        }
        catch (Exception ex)
        {
            Log.Info($"Decoder low-latency mode unavailable: {ex.Message}");
        }
    }
}
