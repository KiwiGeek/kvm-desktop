using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using JetKVM.Desktop.Core;
using Windows.Win32;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Media.MediaFoundation;

namespace JetKVM.Desktop.Native;

internal sealed class DecodedPicture : IDisposable
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public byte[]? Bgra { get; init; }
    public bool Gpu { get; init; }
    public nint Surface { get; init; }
    public int ByteCount => Width * Height * 4;
    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0 && Bgra != null)
            BgraBufferPool.Return(Bgra);
    }
}

/// <summary>
/// Reuses 1080p BGRA buffers. The shared ArrayPool ignores arrays larger than 1 MB,
/// so renting a new 8 MB buffer every frame floods the large object heap.
/// </summary>
internal static class BgraBufferPool
{
    private static readonly ConcurrentBag<byte[]> Free = [];

    public static byte[] Rent(int size)
    {
        if (Free.TryTake(out var buffer) && buffer.Length >= size)
            return buffer;
        return new byte[size];
    }

    public static void Return(byte[] buffer)
    {
        if (Free.Count < 4)
            Free.Add(buffer);
    }
}

/// <summary>Media Foundation H.264 / HEVC decoder. HEVC needs the HEVC Video Extensions.</summary>
internal sealed class MfVideoDecoder : IDisposable
{
    private readonly object _gate = new();
    private IMFTransform? _transform;
    private IMFActivate? _activate;
    private VideoCodec _codec;
    private bool _typesSet;
    private bool _streaming;
    private int _decodeErrors;
    private int _width;
    private int _height;
    private int _stride;
    private long _sampleTime;
    private bool _disposed;
    private byte[]? _nv12;
    private int _nv12Bytes;
    private bool _hasNv12;
    private bool _hasGpu;
    private bool _hardware;
    private D3dVideoDevice? _gpu;
    private IMFSample? _outputSample;
    private IMFMediaBuffer? _outputBuffer;
    private uint _outputBufferSize;
    private IMFSample? _inputSample;
    private IMFMediaBuffer? _inputBuffer;
    private uint _inputBufferSize;
    private bool _loggedStreamInfo;

    public VideoCodec Codec => _codec;
    public bool OutputReady => _typesSet;
    public bool Hardware => _hardware;
    public bool GpuPresent => _gpu is { Ready: true };

    public static bool CanCreate(VideoCodec codec)
    {
        var decoder = MfRuntime.CreateDecoder(codec, out var activate);
        if (decoder == null) return false;
        Marshal.ReleaseComObject(decoder);
        try { activate?.ShutdownObject(); } catch { /* ignore */ }
        if (activate != null) Marshal.ReleaseComObject(activate);
        return true;
    }

    public bool Ensure(VideoCodec codec)
    {
        lock (_gate)
        {
            if (_transform != null && _codec == codec) return true;
            DisposeTransform();
            _codec = codec;
            _gpu = D3dVideoDevice.TryCreate();
            _transform = MfRuntime.CreateDecoder(codec, _gpu, out _activate, out _hardware);
            if (_transform == null)
            {
                Log.Error($"No Media Foundation decoder for {codec}");
                DisposeGpu();
                return false;
            }
            if (!SetInputType(codec))
            {
                DisposeTransform();
                return false;
            }
            // HEVC will not take samples until both the input and NV12 output types are set.
            var outputReady = false;
            try { outputReady = SelectNv12Output(); } catch (Exception ex) { Log.Info($"Output type not ready yet: {ex.Message}"); }
            Log.Info($"{codec} output type ready={outputReady}");
            if (outputReady) StartStreaming();
            else _streaming = false;
            _decodeErrors = 0;
            _hasNv12 = false;
            _hasGpu = false;
            _loggedStreamInfo = false;
            return true;
        }
    }

    /// <summary>Decode one access unit and keep the newest NV12 picture. Does not convert to BGRA.</summary>
    public bool Decode(byte[] encoded)
    {
        lock (_gate)
        {
            if (_transform == null) return false;
            var annexb = AnnexB.EnsureStartCodes(encoded);
            try
            {
                if (!_typesSet && !SelectNv12Output())
                    return false;
                if (!_streaming) StartStreaming();

                var sample = CreateSample(annexb);
                try
                {
                    _transform.ProcessInput(0, sample, 0);
                }
                catch (COMException ex) when (ex.HResult == MfRuntime.NotAccepting)
                {
                    DrainOutput();
                    _transform.ProcessInput(0, sample, 0);
                }

                return DrainOutput();
            }
            catch (COMException ex) when (ex.HResult == MfRuntime.NeedMoreInput)
            {
                return false;
            }
            catch (Exception ex)
            {
                _decodeErrors++;
                if (_decodeErrors <= 3 || _decodeErrors % 60 == 0)
                    Log.Error($"Decode failed ({_codec}) #{_decodeErrors}", ex);
                return false;
            }
        }
    }

    public DecodedPicture? ConvertLatest()
    {
        lock (_gate)
        {
            if (_width <= 0 || _height <= 0) return null;
            if (_hasGpu && _gpu is { SurfacePointer: not 0 })
            {
                _hasGpu = false;
                return new DecodedPicture
                {
                    Width = _width,
                    Height = _height,
                    Gpu = true,
                    Surface = _gpu.SurfacePointer,
                };
            }
            if (!_hasNv12 || _nv12 == null) return null;
            if (_gpu != null)
            {
                unsafe
                {
                    fixed (byte* src = _nv12)
                    {
                        if (_gpu.BlitCpuNv12((nint)src, _width, _height, _width))
                        {
                            _hasNv12 = false;
                            return new DecodedPicture
                            {
                                Width = _width,
                                Height = _height,
                                Gpu = true,
                                Surface = _gpu.SurfacePointer,
                            };
                        }
                    }
                }
            }
            var bytes = _width * _height * 4;
            var bgra = BgraBufferPool.Rent(bytes);
            unsafe
            {
                fixed (byte* src = _nv12)
                fixed (byte* dst = bgra)
                    Nv12Convert.ToBgra(src, _nv12Bytes, _width, _height, _width, dst);
            }
            _hasNv12 = false;
            return new DecodedPicture { Width = _width, Height = _height, Bgra = bgra };
        }
    }

    private bool DrainOutput()
    {
        var produced = false;
        while (true)
        {
            try
            {
                if (!_typesSet && !SelectNv12Output())
                    return produced;

                unsafe
                {
                    MFT_OUTPUT_STREAM_INFO info = default;
                    _transform!.GetOutputStreamInfo(0, &info);
                    if (!_loggedStreamInfo)
                    {
                        Log.Info($"Decoder output stream flags=0x{info.dwFlags:X} size={info.cbSize}");
                        _loggedStreamInfo = true;
                    }
                    IMFSample? outputSample = null;
                    var provides = (info.dwFlags & MfRuntime.OutputProvidesSamples) != 0;
                    if (!provides)
                    {
                        var size = info.cbSize != 0 ? info.cbSize : (uint)Math.Max(1, _width * _height * 2);
                        EnsureOutputSample(size);
                        outputSample = _outputSample;
                    }

                    var buffers = new MFT_OUTPUT_DATA_BUFFER[1];
                    buffers[0].dwStreamID = 0;
                    if (outputSample != null) buffers[0].pSample = outputSample;
                    try
                    {
                        _transform.ProcessOutput(0, 1, buffers, out _);
                    }
                    catch (COMException ex) when (ex.HResult == MfRuntime.NeedMoreInput)
                    {
                        ReleaseProvidedSample(buffers[0], provides);
                        return produced;
                    }
                    catch (COMException ex) when (ex.HResult == MfRuntime.StreamChange)
                    {
                        ReleaseProvidedSample(buffers[0], provides);
                        _typesSet = false;
                        continue;
                    }

                    var sample = buffers[0].pSample ?? outputSample;
                    if (sample == null)
                    {
                        ReleaseProvidedSample(buffers[0], provides);
                        return produced;
                    }

                    produced |= PresentSample(sample);
                    ReleaseProvidedSample(buffers[0], provides);
                }
            }
            catch (COMException ex) when (ex.HResult == MfRuntime.NeedMoreInput)
            {
                return produced;
            }
        }
    }

    private bool PresentSample(IMFSample sample)
    {
        if (_gpu != null && TryBlitDxgi(sample))
            return true;
        return CopyNv12(sample);
    }

    private bool TryBlitDxgi(IMFSample sample)
    {
        IMFMediaBuffer? buffer = null;
        ID3D11Texture2D? texture = null;
        try
        {
            sample.GetBufferByIndex(0, out buffer);
            if (buffer is not IMFDXGIBuffer dxgi) return false;
            dxgi.GetResource(out texture);
            dxgi.GetSubresourceIndex(out var subresource);
            if (_width <= 0 || _height <= 0) RefreshOutputSize();
            if (_width <= 0 || _height <= 0 || texture == null) return false;
            if (!_gpu!.BlitNv12Texture(texture, subresource, _width, _height)) return false;
            _hasGpu = true;
            _hasNv12 = false;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (texture != null) Marshal.ReleaseComObject(texture);
            if (buffer != null) Marshal.ReleaseComObject(buffer);
        }
    }

    private bool CopyNv12(IMFSample sample)
    {
        sample.ConvertToContiguousBuffer(out var buffer);
        try
        {
            unsafe
            {
                byte* ptr;
                uint current;
                buffer.Lock(&ptr, null, &current);
                try
                {
                    if (_width <= 0 || _height <= 0) RefreshOutputSize();
                    if (_width <= 0 || _height <= 0) return false;
                    var stride = _stride > 0 ? _stride : _width;
                    var needed = stride * _height * 3 / 2;
                    if (current < needed && current < _width * _height * 3 / 2) return false;
                    var tight = _width * _height * 3 / 2;
                    if (_nv12 == null || _nv12.Length < tight)
                        _nv12 = new byte[tight];
                    if (stride == _width)
                    {
                        Marshal.Copy((nint)ptr, _nv12, 0, Math.Min(tight, (int)current));
                    }
                    else
                    {
                        for (var y = 0; y < _height; y++)
                            Marshal.Copy((nint)(ptr + y * stride), _nv12, y * _width, _width);
                        var uvSrc = ptr + stride * _height;
                        var uvDst = _width * _height;
                        for (var y = 0; y < _height / 2; y++)
                            Marshal.Copy((nint)(uvSrc + y * stride), _nv12, uvDst + y * _width, _width);
                    }
                    _nv12Bytes = tight;
                    _hasNv12 = true;
                    _hasGpu = false;
                    return true;
                }
                finally
                {
                    buffer.Unlock();
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(buffer);
        }
    }

    private bool SetInputType(VideoCodec codec)
    {
        PInvoke.MFCreateMediaType(out var type).ThrowOnFailure();
        try
        {
            unsafe
            {
                var majorKey = PInvoke.MF_MT_MAJOR_TYPE;
                var major = PInvoke.MFMediaType_Video;
                var subKey = PInvoke.MF_MT_SUBTYPE;
                var sub = codec == VideoCodec.H265 ? PInvoke.MFVideoFormat_HEVC : PInvoke.MFVideoFormat_H264;
                type.SetGUID(&majorKey, &major);
                type.SetGUID(&subKey, &sub);
            }
            // The HEVC decoder looks up MF_MT_FRAME_SIZE on the input type when the output
            // type is set. Any placeholder size works; the real size arrives with a stream change.
            FillNv12Attributes(type);
            _transform!.SetInputType(0, type, 0);
            try
            {
                _transform.GetInputCurrentType(0, out var current);
                Marshal.ReleaseComObject(current);
                Log.Info($"SetInputType {codec} ok");
            }
            catch (Exception ex)
            {
                Log.Error($"GetInputCurrentType {codec} failed after SetInputType", ex);
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"SetInputType {codec} failed", ex);
            return false;
        }
        finally
        {
            Marshal.ReleaseComObject(type);
        }
    }

    private bool SelectNv12Output()
    {
        for (uint i = 0; i < 32; i++)
        {
            IMFMediaType type;
            try { _transform!.GetOutputAvailableType(0, i, out type); }
            catch (COMException) { break; }
            try
            {
                unsafe
                {
                    var subKey = PInvoke.MF_MT_SUBTYPE;
                    Guid subtype;
                    try { type.GetGUID(&subKey, &subtype); }
                    catch (COMException) { continue; }
                    if (subtype != PInvoke.MFVideoFormat_NV12) continue;
                }
                try
                {
                    FillNv12Attributes(type);
                    _transform!.SetOutputType(0, type, 0);
                    _typesSet = true;
                    RefreshOutputSize();
                    return true;
                }
                catch (COMException ex)
                {
                    Log.Info($"NV12 output type {i} rejected: 0x{ex.HResult:X8} {ex.Message}");
                }
            }
            finally
            {
                Marshal.ReleaseComObject(type);
            }
        }

        // Last resort: offer a bare NV12 type and let the decoder fill in the size.
        try
        {
            PInvoke.MFCreateMediaType(out var fallback).ThrowOnFailure();
            try
            {
                unsafe
                {
                    var majorKey = PInvoke.MF_MT_MAJOR_TYPE;
                    var major = PInvoke.MFMediaType_Video;
                    var subKey = PInvoke.MF_MT_SUBTYPE;
                    var nv12 = PInvoke.MFVideoFormat_NV12;
                    fallback.SetGUID(&majorKey, &major);
                    fallback.SetGUID(&subKey, &nv12);
                }
                FillNv12Attributes(fallback);
                _transform!.SetOutputType(0, fallback, 0);
                _typesSet = true;
                RefreshOutputSize();
                return true;
            }
            finally
            {
                Marshal.ReleaseComObject(fallback);
            }
        }
        catch (COMException ex)
        {
            Log.Info($"NV12 output type not accepted yet: 0x{ex.HResult:X8} {ex.Message}");
            return false;
        }
    }

    private static void FillNv12Attributes(IMFMediaType type)
    {
        unsafe
        {
            try
            {
                var sizeKey = PInvoke.MF_MT_FRAME_SIZE;
                type.GetUINT64(&sizeKey, out _);
            }
            catch (COMException)
            {
                var sizeKey = PInvoke.MF_MT_FRAME_SIZE;
                type.SetUINT64(&sizeKey, (1920UL << 32) | 1080UL);
            }
            try
            {
                var interlaceKey = PInvoke.MF_MT_INTERLACE_MODE;
                type.GetUINT32(&interlaceKey, out _);
            }
            catch (COMException)
            {
                var interlaceKey = PInvoke.MF_MT_INTERLACE_MODE;
                type.SetUINT32(&interlaceKey, (uint)MFVideoInterlaceMode.MFVideoInterlace_Progressive);
            }
            try
            {
                var parKey = PInvoke.MF_MT_PIXEL_ASPECT_RATIO;
                type.GetUINT64(&parKey, out _);
            }
            catch (COMException)
            {
                var parKey = PInvoke.MF_MT_PIXEL_ASPECT_RATIO;
                type.SetUINT64(&parKey, (1UL << 32) | 1UL);
            }
        }
    }

    private void StartStreaming()
    {
        _transform!.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0);
        _transform.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);
        _streaming = true;
    }

    private void RefreshOutputSize()
    {
        try
        {
            _transform!.GetOutputCurrentType(0, out var type);
            try
            {
                unsafe
                {
                    var sizeKey = PInvoke.MF_MT_FRAME_SIZE;
                    type.GetUINT64(&sizeKey, out var packed);
                    _width = (int)(packed >> 32);
                    _height = (int)(packed & 0xFFFFFFFF);
                    try
                    {
                        var strideKey = PInvoke.MF_MT_DEFAULT_STRIDE;
                        type.GetUINT32(&strideKey, out var stride);
                        _stride = (int)stride;
                    }
                    catch (COMException)
                    {
                        _stride = _width;
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(type);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Reading decoder output size failed", ex);
        }
    }

    private IMFSample CreateSample(byte[] data)
    {
        EnsureInputSample((uint)data.Length);
        unsafe
        {
            byte* ptr;
            uint max;
            _inputBuffer!.Lock(&ptr, &max, null);
            try
            {
                Marshal.Copy(data, 0, (nint)ptr, data.Length);
                _inputBuffer.SetCurrentLength((uint)data.Length);
            }
            finally
            {
                _inputBuffer.Unlock();
            }
        }
        _inputSample!.SetSampleTime(_sampleTime);
        _sampleTime += 166_667; // ~60 fps in 100 ns units
        return _inputSample;
    }

    private void EnsureOutputSample(uint size)
    {
        if (_outputSample != null && _outputBufferSize >= size) return;
        ReleaseOutputSample();
        PInvoke.MFCreateSample(out _outputSample).ThrowOnFailure();
        PInvoke.MFCreateMemoryBuffer(size, out _outputBuffer).ThrowOnFailure();
        _outputSample.AddBuffer(_outputBuffer);
        _outputBufferSize = size;
    }

    private void EnsureInputSample(uint size)
    {
        if (_inputSample != null && _inputBufferSize >= size) return;
        ReleaseInputSample();
        PInvoke.MFCreateMemoryBuffer(size, out _inputBuffer).ThrowOnFailure();
        PInvoke.MFCreateSample(out _inputSample).ThrowOnFailure();
        _inputSample.AddBuffer(_inputBuffer);
        _inputBufferSize = size;
    }

    private static void ReleaseProvidedSample(MFT_OUTPUT_DATA_BUFFER buffer, bool provides)
    {
        if (provides && buffer.pSample != null)
            Marshal.ReleaseComObject(buffer.pSample);
        if (buffer.pEvents != null) Marshal.ReleaseComObject(buffer.pEvents);
    }

    private void ReleaseOutputSample()
    {
        if (_outputBuffer != null) { try { Marshal.ReleaseComObject(_outputBuffer); } catch { /* ignore */ } _outputBuffer = null; }
        if (_outputSample != null) { try { Marshal.ReleaseComObject(_outputSample); } catch { /* ignore */ } _outputSample = null; }
        _outputBufferSize = 0;
    }

    private void ReleaseInputSample()
    {
        if (_inputBuffer != null) { try { Marshal.ReleaseComObject(_inputBuffer); } catch { /* ignore */ } _inputBuffer = null; }
        if (_inputSample != null) { try { Marshal.ReleaseComObject(_inputSample); } catch { /* ignore */ } _inputSample = null; }
        _inputBufferSize = 0;
    }

    private void DisposeTransform()
    {
        ReleaseOutputSample();
        ReleaseInputSample();
        if (_transform != null)
        {
            try { Marshal.ReleaseComObject(_transform); } catch { /* ignore */ }
            _transform = null;
        }
        if (_activate != null)
        {
            try { _activate.ShutdownObject(); } catch { /* ignore */ }
            try { Marshal.ReleaseComObject(_activate); } catch { /* ignore */ }
            _activate = null;
        }
        DisposeGpu();
        _hardware = false;
        _hasGpu = false;
    }

    private void DisposeGpu()
    {
        _gpu?.Dispose();
        _gpu = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_gate) DisposeTransform();
    }
}
