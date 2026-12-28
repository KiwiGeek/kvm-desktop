using JetKVM.Desktop.Native;
using SIPSorcery.Media;
using SIPSorceryMedia.Abstractions;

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
    public void D3dVideoDeviceCanCreateOnThisPc()
    {
        using var gpu = D3dVideoDevice.TryCreate();
        Assert.NotNull(gpu);
        Assert.NotNull(gpu!.DxgiManager);
        var nv12 = new byte[64 * 64 * 3 / 2];
        var ptr = System.Runtime.InteropServices.Marshal.AllocHGlobal(nv12.Length);
        try
        {
            System.Runtime.InteropServices.Marshal.Copy(nv12, 0, ptr, nv12.Length);
            Assert.True(gpu.BlitCpuNv12(ptr, 64, 64, 64));
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(ptr);
        }
        Assert.NotEqual(0, gpu.SurfacePointer);
        Assert.Equal(64, gpu.Width);
        Assert.Equal(64, gpu.Height);
    }

    [Fact]
    public void VirtualMediaStateParsesMountedStorage()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""
            {"source":"Storage","mode":"CDROM","filename":"debian.iso","size":123456}
            """);
        var state = VirtualMediaState.Parse(doc.RootElement);
        Assert.NotNull(state);
        Assert.True(state!.IsMounted);
        Assert.Equal("debian.iso", state.Filename);
        Assert.Contains("CD-ROM", state.Describe());
        Assert.Null(VirtualMediaState.Parse(default));
    }

    [Fact]
    public void StorageFileListSkipsIncompleteUploads()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""
            {"files":[{"filename":"boot.iso","size":10,"createdAt":"2026-12-28T12:00:00Z"},{"filename":"boot.iso.incomplete","size":4}]}
            """);
        var files = StorageFileInfo.ParseList(doc.RootElement);
        Assert.Single(files);
        Assert.Equal("boot.iso", files[0].Filename);
        Assert.Equal(VirtualMediaMode.CdRom, VirtualMediaNames.DefaultMode("boot.iso"));
        Assert.Equal("CDROM", VirtualMediaNames.FirmwareMode(VirtualMediaMode.CdRom));
        Assert.Equal("Disk", VirtualMediaNames.FirmwareMode(VirtualMediaMode.Disk));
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
    public void TypeTextPasteMessageUsesFirmwareLayout()
    {
        var bytes = HidProtocol.TypeTextMessage("Hi", (byte)(HidProtocol.TypeTextPaste | HidProtocol.TypeTextFirst | HidProtocol.TypeTextLast), 3, 20);
        Assert.Equal(0x0A, bytes[0]);
        Assert.Equal(7, bytes[1]);
        Assert.Equal(3, bytes[2]);
        Assert.Equal(0, bytes[3]);
        Assert.Equal(20, bytes[4]);
        Assert.Equal("Hi"u8.ToArray(), bytes[5..]);
    }

    [Fact]
    public void FileChunkPrefixesLittleEndianTransferId()
    {
        var bytes = HidProtocol.FileChunk(0x01020304, [0xAA, 0xBB]);
        Assert.Equal(new byte[] { 0x04, 0x03, 0x02, 0x01, 0xAA, 0xBB }, bytes);
        Assert.True(HidProtocol.IsGuestFileName("notes.txt"));
        Assert.False(HidProtocol.IsGuestFileName(".."));
        Assert.False(HidProtocol.IsGuestFileName("a/b.txt"));
    }

    [Fact]
    public void OsServicesSettingsParseFirmwareJson()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""
            {"enabled":true,"terminal_enabled":false,"files_enabled":true,"video_enabled":false,"clipboard_enabled":true,"accessibility_enabled":false}
            """);
        var settings = OsServicesSettings.Parse(doc.RootElement);
        Assert.True(settings.Enabled);
        Assert.False(settings.TerminalEnabled);
        Assert.True(settings.FilesEnabled);
        Assert.False(settings.VideoEnabled);
        Assert.True(settings.ClipboardEnabled);
        Assert.False(settings.AccessibilityEnabled);
        Assert.False(settings.With("clipboard_enabled", false).ClipboardEnabled);
    }

    [Fact]
    public void OsServicesStatusReadsVideoState()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""
            {"osServices":{"enabled":true,"connected":true,"clipboard":false,"video":false,"os":"linux"}}
            """);
        var status = OsServicesStatus.Parse(doc.RootElement);
        Assert.NotNull(status);
        Assert.True(status!.Enabled);
        Assert.True(status.Connected);
        Assert.False(status.Clipboard);
        Assert.Equal("linux", status.Os);
        Assert.Contains("Clipboard sharing is off", status.Describe());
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

    [Fact]
    public void PcmuAudioRoundTripKeepsTelephonyRate()
    {
        using var codec = new AudioEncoder();
        var format = new AudioFormat(AudioCodecsEnum.PCMU, 0, 8000, 1, null);
        var pcm = Tone(160, 8000);
        var encoded = codec.EncodeAudio(pcm, format);
        var decoded = codec.DecodeAudio(encoded, format);
        Assert.Equal(160, encoded.Length);
        Assert.Equal(160, decoded.Length);
        Assert.Contains(decoded, s => s != 0);
    }

    [Fact]
    public void G722AudioRoundTripProducesWidebandPcm()
    {
        using var codec = new AudioEncoder();
        var format = new AudioFormat(AudioCodecsEnum.G722, 9, 16000, 8000, 1, null);
        var pcm = Tone(320, 16000);
        var encoded = codec.EncodeAudio(pcm, format);
        var decoded = codec.DecodeAudio(encoded, format);
        Assert.Equal(160, encoded.Length);
        Assert.Equal(320, decoded.Length);
        Assert.Contains(decoded, s => s != 0);
        Assert.Equal(16000, HdmiAudioPlayer.PlaybackRate(format));
    }

    [Fact]
    public void WaveOutPlayerAcceptsSilenceWithoutThrowing()
    {
        using var player = new WaveOutPlayer();
        player.Write(new short[320], 16000);
        player.Stop();
    }

    private static short[] Tone(int samples, int rate)
    {
        var pcm = new short[samples];
        for (var i = 0; i < samples; i++)
            pcm[i] = (short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 8000);
        return pcm;
    }
}
