using JetKVM.Desktop.Core;

namespace JetKVM.Desktop.Native;

/// <summary>Detects whether Windows can decode HEVC (typically after installing the HEVC Video Extensions).</summary>
public static class HevcCapability
{
    private static readonly Lazy<bool> Available = new(Probe);

    public static bool IsDecoderAvailable => Available.Value;

    private static bool Probe()
    {
        try
        {
            var decoder = MfRuntime.CreateDecoder(VideoCodec.H265, out var activate);
            if (decoder == null)
            {
                Log.Info("HEVC decoder not found; native session will offer H.264 only");
                return false;
            }
            System.Runtime.InteropServices.Marshal.ReleaseComObject(decoder);
            try { activate?.ShutdownObject(); } catch { /* ignore */ }
            if (activate != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(activate);
            Log.Info("HEVC decoder found; native session will offer H.265");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("HEVC decoder probe failed", ex);
            return false;
        }
    }
}

public enum VideoCodec
{
    H264,
    H265,
}
