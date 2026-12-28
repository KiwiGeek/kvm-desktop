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

    public static IMFTransform? CreateDecoder(VideoCodec codec) => CreateDecoder(codec, out _);

    public static IMFTransform? CreateDecoder(VideoCodec codec, out IMFActivate? owner)
    {
        owner = null;
        var subtype = codec == VideoCodec.H265 ? PInvoke.MFVideoFormat_HEVC : PInvoke.MFVideoFormat_H264;
        foreach (var activate in EnumerateDecoders(subtype, hardware: false).Concat(EnumerateDecoders(subtype, hardware: true)))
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
                            // Keep the activate alive: ShutdownObject tears down the MFT we just created.
                            owner = activate;
                            keep = true;
                            Log.Info($"Using {codec} decoder");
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
