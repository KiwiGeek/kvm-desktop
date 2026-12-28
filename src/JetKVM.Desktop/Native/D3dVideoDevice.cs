using System.Runtime.InteropServices;
using JetKVM.Desktop.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D10;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Direct3D9;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Media.MediaFoundation;

namespace JetKVM.Desktop.Native;

/// <summary>
/// D3D11 video device used for hardware decode, NV12-to-BGRA conversion, and a shared
/// surface that WPF D3DImage can present.
/// </summary>
internal sealed class D3dVideoDevice : IDisposable
{
    private readonly object _gate = new();
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private ID3D11VideoDevice? _videoDevice;
    private ID3D11VideoContext? _videoContext;
    private ID3D11VideoProcessorEnumerator? _enumerator;
    private ID3D11VideoProcessor? _processor;
    private ID3D11Texture2D? _presentTexture;
    private ID3D11VideoProcessorOutputView? _outputView;
    private ID3D11Texture2D? _uploadNv12;
    private IDirect3D9Ex? _d3d9;
    private IDirect3DDevice9Ex? _d3d9Device;
    private IDirect3DTexture9? _d3d9Texture;
    private IDirect3DSurface9? _d3d9Surface;
    private IMFDXGIDeviceManager? _dxgiManager;
    private uint _resetToken;
    private int _width;
    private int _height;
    private bool _disposed;

    public IMFDXGIDeviceManager? DxgiManager => _dxgiManager;
    public nint SurfacePointer { get; private set; }
    public int Width => _width;
    public int Height => _height;
    public bool Ready => _device != null && _d3d9Surface != null;

    public static D3dVideoDevice? TryCreate()
    {
        var gpu = new D3dVideoDevice();
        try
        {
            gpu.Initialize();
            return gpu;
        }
        catch (Exception ex)
        {
            Log.Info($"D3D video device unavailable: {ex.Message}");
            gpu.Dispose();
            return null;
        }
    }

    public bool BlitNv12Texture(ID3D11Texture2D source, uint subresource, int width, int height)
    {
        lock (_gate)
        {
            if (!EnsureSize_NoLock(width, height)) return false;
            return BlitNv12Texture_NoLock(source, subresource);
        }
    }

    public bool BlitCpuNv12(nint nv12, int width, int height, int stride)
    {
        lock (_gate)
        {
            if (!EnsureSize_NoLock(width, height) || _context == null || _uploadNv12 == null)
                return false;
            try
            {
                unsafe
                {
                    var srcDepth = (uint)(stride * height);
                    _context.UpdateSubresource(_uploadNv12, 0, null, (void*)nv12, (uint)stride, srcDepth);
                }
                return BlitNv12Texture_NoLock(_uploadNv12, 0);
            }
            catch (Exception ex)
            {
                Log.Error("NV12 upload failed", ex);
                return false;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseSizeResources();
            ReleaseCom(ref _videoContext);
            ReleaseCom(ref _videoDevice);
            ReleaseCom(ref _context);
            ReleaseCom(ref _device);
            ReleaseCom(ref _dxgiManager);
            ReleaseCom(ref _d3d9Device);
            ReleaseCom(ref _d3d9);
        }
    }

    private void Initialize()
    {
        MfRuntime.EnsureStarted();
        var flags = D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT
                    | D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_VIDEO_SUPPORT;
        D3D_FEATURE_LEVEL[] levels =
        [
            D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_1,
            D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_0,
            D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_10_1,
            D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_10_0,
        ];
        PInvoke.D3D11CreateDevice(
            null,
            D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE,
            default,
            flags,
            levels,
            PInvoke.D3D11_SDK_VERSION,
            out _device,
            out _,
            out _context).ThrowOnFailure();

        if (_device is ID3D10Multithread mt)
            mt.SetMultithreadProtected(true);
        else if (_device is ID3D11Multithread mt11)
            mt11.SetMultithreadProtected(true);

        _videoDevice = _device as ID3D11VideoDevice
                       ?? throw new InvalidOperationException("D3D11 video device is unavailable");
        _videoContext = _context as ID3D11VideoContext
                        ?? throw new InvalidOperationException("D3D11 video context is unavailable");

        PInvoke.MFCreateDXGIDeviceManager(out _resetToken, out _dxgiManager).ThrowOnFailure();
        _dxgiManager.ResetDevice(_device, _resetToken);

        CreateD3d9();
        Log.Info("D3D11 video device ready for hardware decode and present");
    }

    private unsafe void CreateD3d9()
    {
        PInvoke.Direct3DCreate9Ex(PInvoke.D3D_SDK_VERSION, out _d3d9).ThrowOnFailure();
        var hwnd = PInvoke.GetDesktopWindow();
        var present = new D3DPRESENT_PARAMETERS
        {
            Windowed = true,
            SwapEffect = D3DSWAPEFFECT.D3DSWAPEFFECT_DISCARD,
            hDeviceWindow = hwnd,
            PresentationInterval = 0,
        };
        _d3d9.CreateDeviceEx(
            0,
            D3DDEVTYPE.D3DDEVTYPE_HAL,
            hwnd,
            (uint)(PInvoke.D3DCREATE_HARDWARE_VERTEXPROCESSING | PInvoke.D3DCREATE_MULTITHREADED | PInvoke.D3DCREATE_FPU_PRESERVE),
            &present,
            null,
            out _d3d9Device);
    }

    private bool EnsureSize_NoLock(int width, int height)
    {
        if (_disposed || _device == null || width <= 0 || height <= 0) return false;
        if (_width == width && _height == height && _presentTexture != null) return true;
        try
        {
            ReleaseSizeResources();
            CreateSizeResources(width, height);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("D3D video surface recreate failed", ex);
            ReleaseSizeResources();
            return false;
        }
    }

    private bool BlitNv12Texture_NoLock(ID3D11Texture2D source, uint subresource)
    {
        if (_videoDevice == null || _videoContext == null || _processor == null || _enumerator == null || _outputView == null)
            return false;
        ID3D11VideoProcessorInputView? inputView = null;
        try
        {
            source.GetDesc(out var texDesc);
            var desc = new D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC
            {
                FourCC = 0,
                ViewDimension = texDesc.ArraySize > 1
                    ? (D3D11_VPIV_DIMENSION)2 // TEXTURE2DARRAY; CsWin32 only emitted TEXTURE2D
                    : D3D11_VPIV_DIMENSION.D3D11_VPIV_DIMENSION_TEXTURE2D,
            };
            if (texDesc.ArraySize > 1)
                desc.Texture2D.ArraySlice = subresource;
            else
                desc.Texture2D.MipSlice = 0;
            _videoDevice.CreateVideoProcessorInputView(source, _enumerator, desc, out inputView);
            Blit(inputView);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("GPU NV12 blit failed", ex);
            return false;
        }
        finally
        {
            if (inputView != null) Marshal.ReleaseComObject(inputView);
        }
    }

    private void Blit(ID3D11VideoProcessorInputView inputView)
    {
        var stream = new D3D11_VIDEO_PROCESSOR_STREAM
        {
            Enable = true,
            pInputSurface = inputView,
        };
        _videoContext!.VideoProcessorBlt(_processor, _outputView, 0, [stream]);
        _context!.Flush();
    }

    private void CreateSizeResources(int width, int height)
    {
        _width = width;
        _height = height;

        var presentDesc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET,
            MiscFlags = D3D11_RESOURCE_MISC_FLAG.D3D11_RESOURCE_MISC_SHARED,
        };
        _device!.CreateTexture2D(presentDesc, null, out _presentTexture);

        var uploadDesc = presentDesc;
        uploadDesc.Format = DXGI_FORMAT.DXGI_FORMAT_NV12;
        uploadDesc.BindFlags = D3D11_BIND_FLAG.D3D11_BIND_DECODER | D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE;
        uploadDesc.MiscFlags = default;
        _device.CreateTexture2D(uploadDesc, null, out _uploadNv12);

        var content = new D3D11_VIDEO_PROCESSOR_CONTENT_DESC
        {
            InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT.D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE,
            InputWidth = (uint)width,
            InputHeight = (uint)height,
            OutputWidth = (uint)width,
            OutputHeight = (uint)height,
            Usage = D3D11_VIDEO_USAGE.D3D11_VIDEO_USAGE_PLAYBACK_NORMAL,
        };
        _videoDevice!.CreateVideoProcessorEnumerator(content, out _enumerator);
        var enumerator = _enumerator ?? throw new InvalidOperationException("Video processor enumerator was not created");
        _videoDevice!.CreateVideoProcessor(enumerator, 0, out _processor);

        var outputDesc = new D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC
        {
            ViewDimension = D3D11_VPOV_DIMENSION.D3D11_VPOV_DIMENSION_TEXTURE2D,
        };
        _videoDevice!.CreateVideoProcessorOutputView(_presentTexture!, enumerator, outputDesc, out _outputView);

        var dxgi = _presentTexture as IDXGIResource
                   ?? throw new InvalidOperationException("Present texture is not a DXGI resource");
        dxgi.GetSharedHandle(out var sharedHandle);
        try
        {
            var shared = new HANDLE(sharedHandle.DangerousGetHandle());
            _d3d9Device!.CreateTexture(
                (uint)width,
                (uint)height,
                1,
                (uint)PInvoke.D3DUSAGE_RENDERTARGET,
                D3DFORMAT.D3DFMT_A8R8G8B8,
                D3DPOOL.D3DPOOL_DEFAULT,
                out _d3d9Texture,
                ref shared);
        }
        finally
        {
            sharedHandle.Dispose();
        }
        _d3d9Texture!.GetSurfaceLevel(0, out _d3d9Surface);
        SurfacePointer = Marshal.GetIUnknownForObject(_d3d9Surface!);
        Log.Info($"D3D present surface {width}x{height}");
    }

    private void ReleaseSizeResources()
    {
        if (SurfacePointer != 0)
        {
            Marshal.Release(SurfacePointer);
            SurfacePointer = 0;
        }
        ReleaseCom(ref _d3d9Surface);
        ReleaseCom(ref _d3d9Texture);
        ReleaseCom(ref _outputView);
        ReleaseCom(ref _processor);
        ReleaseCom(ref _enumerator);
        ReleaseCom(ref _uploadNv12);
        ReleaseCom(ref _presentTexture);
        _width = 0;
        _height = 0;
    }

    private static void ReleaseCom<T>(ref T? com) where T : class
    {
        if (com == null) return;
        try { Marshal.ReleaseComObject(com); } catch { /* ignore */ }
        com = null;
    }
}
