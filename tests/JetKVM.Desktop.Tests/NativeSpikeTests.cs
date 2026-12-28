using JetKVM.Desktop.Native;

namespace JetKVM.Desktop.Tests;

public class NativeSpikeTests
{
    [Fact]
    public void HevcProbeDoesNotThrow()
    {
        var available = HevcCapability.IsDecoderAvailable;
        Assert.Equal(available, VideoCodecChoice.OfferH265);
        Assert.Contains(available ? "H.265" : "H.264", VideoCodecChoice.DescribeOffer());
    }

    [Fact]
    public void HevcDecoderAcceptsNv12OutputWhenPresent()
    {
        if (!HevcCapability.IsDecoderAvailable) return;
        using var decoder = new MfVideoDecoder();
        Assert.True(decoder.Ensure(VideoCodec.H265));
        Assert.True(decoder.OutputReady);
    }

    [Fact]
    public void H264DecoderAcceptsNv12Output()
    {
        using var decoder = new MfVideoDecoder();
        Assert.True(decoder.Ensure(VideoCodec.H264));
        Assert.True(decoder.OutputReady);
    }

    [Fact]
    public void MapsPhysicalKeysToHidUsages()
    {
        Assert.Equal("KeyA", HidProtocol.CodeFromKey(System.Windows.Input.Key.A, System.Windows.Input.Key.None));
        Assert.Equal("MetaLeft", HidProtocol.CodeFromKey(System.Windows.Input.Key.LWin, System.Windows.Input.Key.None));
        Assert.Equal("Delete", HidProtocol.CodeFromKey(System.Windows.Input.Key.Delete, System.Windows.Input.Key.None));
        Assert.Equal(0x04, HidProtocol.Keys["KeyA"]);
        Assert.Equal(0x28, HidProtocol.Keys["Enter"]);
        Assert.Equal(0x3D, HidProtocol.Keys["F4"]);
        Assert.Equal(0x4C, HidProtocol.Keys["Delete"]);
        Assert.Equal(0x08, HidProtocol.Modifiers["MetaLeft"]);
    }

    [Fact]
    public void PointerReportIsTenBytesBigEndian()
    {
        var bytes = HidProtocol.Pointer(0x0102, 0x7FFF, 1);
        Assert.Equal(10, bytes.Length);
        Assert.Equal(0x03, bytes[0]);
        Assert.Equal(0x00, bytes[1]);
        Assert.Equal(0x00, bytes[2]);
        Assert.Equal(0x01, bytes[3]);
        Assert.Equal(0x02, bytes[4]);
        Assert.Equal(0x00, bytes[5]);
        Assert.Equal(0x00, bytes[6]);
        Assert.Equal(0x7F, bytes[7]);
        Assert.Equal(0xFF, bytes[8]);
        Assert.Equal(1, bytes[9]);
    }

    [Fact]
    public void AnnexBAddsStartCodes()
    {
        var raw = new byte[] { 0x65, 0x88 };
        var annexb = AnnexB.EnsureStartCodes(raw);
        Assert.Equal(new byte[] { 0, 0, 0, 1, 0x65, 0x88 }, annexb);
        Assert.True(AnnexB.LooksLikeKeyframe(VideoCodec.H264, annexb));
    }

    [Fact]
    public void Nv12ConvertMapsLimitedRangeBlackAndWhite()
    {
        // 2x2 NV12: black Y=16, white Y=235, neutral chroma.
        var nv12 = new byte[]
        {
            16, 235,
            16, 235,
            128, 128,
        };
        var bgra = new byte[2 * 2 * 4];
        Nv12Convert.ToBgra(nv12, 2, 2, 2, bgra);
        Assert.Equal(0, bgra[0]);
        Assert.Equal(0, bgra[1]);
        Assert.Equal(0, bgra[2]);
        Assert.Equal(255, bgra[3]);
        Assert.InRange(bgra[4], 250, 255);
        Assert.InRange(bgra[5], 250, 255);
        Assert.InRange(bgra[6], 250, 255);
    }
}
