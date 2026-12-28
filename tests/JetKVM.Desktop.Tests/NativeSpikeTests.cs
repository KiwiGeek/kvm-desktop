using System.Text.Json;
using System.Text.Json.Nodes;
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
    public void KeyboardLedStateReadsHidBitsAndFirmwareJson()
    {
        var hid = KeyboardLedState.FromHid(0b0000_0011);
        Assert.True(hid.NumLock);
        Assert.True(hid.CapsLock);
        Assert.False(hid.ScrollLock);

        using var doc = System.Text.Json.JsonDocument.Parse("""
            {"num_lock":false,"caps_lock":true,"scroll_lock":true,"compose":false,"kana":false,"shift":false}
            """);
        Assert.True(KeyboardLedState.TryParse(doc.RootElement, out var json));
        Assert.False(json.NumLock);
        Assert.True(json.CapsLock);
        Assert.True(json.ScrollLock);
        Assert.False(KeyboardLedState.TryParse(doc.RootElement.GetProperty("compose"), out _));
    }

    [Fact]
    public void KeyboardLockSyncAsksForTheLocksThatDiffer()
    {
        Assert.Equal((false, false), JetKVM.Desktop.Input.KeyboardLockSync.NeedsToggle(true, false, true, false));
        Assert.Equal((true, false), JetKVM.Desktop.Input.KeyboardLockSync.NeedsToggle(false, true, true, true));
        Assert.Equal((false, true), JetKVM.Desktop.Input.KeyboardLockSync.NeedsToggle(true, false, true, true));
        Assert.Equal((true, true), JetKVM.Desktop.Input.KeyboardLockSync.NeedsToggle(false, false, true, true));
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
    public void RelativeMouseReportUsesHidRpcLayout()
    {
        var bytes = HidProtocol.Mouse(-3, 4, 1);
        Assert.Equal(new byte[] { 0x06, 0xFD, 0x04, 0x01 }, bytes);
        Assert.Equal([(0, 0)], HidProtocol.RelativeSteps(0, 0));
        Assert.Equal([(127, -20), (73, 0)], HidProtocol.RelativeSteps(200, -20));
        Assert.Equal([(127, 0), (73, 0)], HidProtocol.RelativeSteps(200, 0));
        Assert.Equal([(-127, 0), (-73, 0)], HidProtocol.RelativeSteps(-200, 0));
    }

    [Fact]
    public void UsbMouseDevicesReadsFirmwareJson()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""
            {"keyboard":true,"absolute_mouse":true,"relative_mouse":false,"mass_storage":true}
            """);
        Assert.True(UsbMouseDevices.TryParse(doc.RootElement, out var mice));
        Assert.True(mice.Absolute);
        Assert.False(mice.Relative);
        Assert.False(mice.RelativeOnly);
        var updated = mice.WithMice(absolute: false, relative: true);
        Assert.False(updated["absolute_mouse"]!.GetValue<bool>());
        Assert.True(updated["relative_mouse"]!.GetValue<bool>());
        Assert.True(updated["keyboard"]!.GetValue<bool>());
        var payload = System.Text.Json.JsonSerializer.Serialize(new { devices = updated });
        Assert.Contains("\"relative_mouse\":true", payload);
        Assert.Contains("\"keyboard\":true", payload);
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

    [Fact]
    public void GuestTerminalProtocolParsesResizeAndCloseLine()
    {
        Assert.Equal("{\"rows\":24,\"cols\":80}", GuestTerminal.ResizeJson(24, 80));
        Assert.Equal("The shell exited", GuestTerminal.CloseReason("\r\n[The shell exited]\r\n"));
        Assert.Null(GuestTerminal.CloseReason("prompt$ "));
        var chunks = GuestTerminal.ChunkInput(new byte[GuestTerminal.InputChunk + 3]).ToArray();
        Assert.Equal(2, chunks.Length);
        Assert.Equal(GuestTerminal.InputChunk, chunks[0].Length);
        Assert.Equal(3, chunks[1].Length);
    }

    [Fact]
    public void VtTerminalWritesTextMovesCursorAndAppliesColor()
    {
        var term = new VtTerminal(20, 5);
        term.FeedText("Hi\r\n\x1b[31mR\x1b[0m");
        Assert.Equal('H', term.CellAt(0, 0).Codepoint);
        Assert.Equal('i', term.CellAt(1, 0).Codepoint);
        Assert.Equal('R', term.CellAt(0, 1).Codepoint);
        Assert.Equal(TerminalLook.Ansi16(1), term.CellAt(0, 1).Fg);
        Assert.Equal(1, term.CursorY);
        Assert.Equal(1, term.CursorX);

        term.FeedText("\x1b[2J\x1b[H");
        Assert.Equal(' ', term.CellAt(0, 0).Codepoint);
        Assert.Equal(0, term.CursorX);
        Assert.Equal(0, term.CursorY);
    }

    [Fact]
    public void DeviceSettingsJsonReadsLayoutsEdidAndUpdateStatus()
    {
        using var layouts = System.Text.Json.JsonDocument.Parse("""[{"id":"en-US","name":"English (US)"},{"id":"de-DE","name":"German"}]""");
        var parsed = DeviceSettingsJson.KeyboardLayouts(layouts.RootElement);
        Assert.Equal(2, parsed.Count);
        Assert.Equal("German", parsed[1].Name);

        using var presets = System.Text.Json.JsonDocument.Parse("""[{"name":"1080p","edid":"00ffffffffffff00"}]""");
        Assert.Equal("1080p", DeviceSettingsJson.EdidPresets(presets.RootElement)[0].Name);

        using var update = System.Text.Json.JsonDocument.Parse("""
            {"local":{"appVersion":"0.4.0","systemVersion":"0.2.0"},"remote":{"appVersion":"0.4.1","systemVersion":"0.2.0"},"appUpdateAvailable":true,"systemUpdateAvailable":false}
            """);
        var offer = DeviceSettingsJson.ParseUpdate(update.RootElement);
        Assert.True(offer.Available);
        Assert.Contains("0.4.1", offer.Describe());
        Assert.DoesNotContain("password", offer.Describe(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GuestFilePullExtractsPayloadDespiteEchoAndAnsi()
    {
        const string raw = "\u001b[32mprintf JK BEGIN\u001b[0m\r\nJKBEGIN\r\nnotes.txt\r\nDocs/\r\nJKSTAT:0\r\nJKEND\r\n$ ";
        Assert.True(GuestFilePull.TryExtractBlock(raw, out var body, out var status, out _));
        Assert.Equal(0, status);
        var entries = GuestFilePull.ParseListing(body);
        Assert.Equal(2, entries.Count);
        Assert.True(entries[0].IsDirectory);
        Assert.Equal("Docs", entries[0].Name);
        Assert.Equal("notes.txt", entries[1].Name);
        Assert.DoesNotContain("JKBEGIN", GuestFilePull.HandshakeCommand(GuestShellKind.Unix), StringComparison.Ordinal);
        Assert.DoesNotContain("JKBEGIN", GuestFilePull.ReadCommand(GuestShellKind.Windows, @"C:\Temp\a.txt"), StringComparison.Ordinal);
        Assert.DoesNotContain("$?", GuestFilePull.ListCommand(GuestShellKind.Unix, "/tmp"), StringComparison.Ordinal);
    }

    [Fact]
    public void GuestFilePullDecodesWrappedBase64AndQuotesPaths()
    {
        var data = GuestFilePull.DecodeBase64("SGVs\r\nbG8=\n");
        Assert.Equal("Hello"u8.ToArray(), data);
        Assert.Equal("'it'\\''s.txt'", GuestFilePull.QuoteUnix("it's.txt"));
        Assert.Equal("'it''s.txt'", GuestFilePull.QuotePowerShell("it's.txt"));
        Assert.Equal("/home/user/Docs", GuestFilePull.Join(GuestShellKind.Unix, "/home/user", "Docs"));
        Assert.Equal(@"C:\Users\me\Docs", GuestFilePull.Join(GuestShellKind.Windows, @"C:\Users\me", "Docs"));
        Assert.Equal("/home", GuestFilePull.Parent(GuestShellKind.Unix, "/home/user"));
        Assert.Equal(@"C:\", GuestFilePull.Parent(GuestShellKind.Windows, @"C:\Users"));
        Assert.Equal(GuestShellKind.Windows, GuestFilePull.PreferShell("windows"));
        Assert.Equal(12, GuestFilePull.ParseSize("  12\n"));
    }

    [Fact]
    public void PowerControlParsesStateAndWakeAddresses()
    {
        var atx = PowerControl.ParseAtx(JsonDocument.Parse("""{"power":true,"hdd":false,"responding":false}""").RootElement);
        Assert.True(atx.Power);
        Assert.False(atx.Hdd);
        Assert.False(atx.Responding);
        Assert.Contains("not responding", atx.Describe(), StringComparison.OrdinalIgnoreCase);

        var dc = PowerControl.ParseDc(JsonDocument.Parse("""{"isOn":true,"voltage":12.1,"current":0.4,"power":4.8,"restoreState":2}""").RootElement);
        Assert.True(dc.IsOn);
        Assert.Equal(12.1, dc.Voltage);
        Assert.Equal(2, dc.RestoreState);

        var devices = PowerControl.ParseWakeDevices(JsonDocument.Parse("""[{"name":"desk","macAddress":"aa:bb:cc:dd:ee:ff","broadcastIP":"10.0.0.255"}]""").RootElement);
        Assert.Single(devices);
        Assert.Equal("desk", devices[0].Name);
        Assert.True(PowerControl.TryNormalizeMac("AABBCCDDEEFF", out var mac));
        Assert.Equal("aa:bb:cc:dd:ee:ff", mac);
        Assert.False(PowerControl.TryNormalizeMac("not-a-mac", out _));
        Assert.True(PowerControl.TryNormalizeBroadcast("", out var blank));
        Assert.Equal("", blank);
        Assert.False(PowerControl.TryNormalizeBroadcast("not-an-ip", out _));
        Assert.Contains("ATX Power Control is not active", AccessoryExtension.MissingMessage(AccessoryExtension.Atx, ""), StringComparison.Ordinal);
        Assert.Contains("Serial Console", AccessoryExtension.MissingMessage(AccessoryExtension.Serial, AccessoryExtension.Atx), StringComparison.Ordinal);
    }

    [Fact]
    public void SerialConsoleWrapsInputAndMapsEnter()
    {
        Assert.Contains("\"type\":\"serial\"", SerialConsole.Envelope("ls"), StringComparison.Ordinal);
        Assert.DoesNotContain("secret", SerialConsole.DescribeSettings(JsonDocument.Parse("""{"baudRate":9600,"dataBits":8,"parity":"none","stopBits":"1"}""").RootElement), StringComparison.Ordinal);
        Assert.Equal("9600 8N1", SerialConsole.DescribeSettings(JsonDocument.Parse("""{"baudRate":9600,"dataBits":8,"parity":"none","stopBits":"1"}""").RootElement));
        Assert.Equal("\n", SerialConsole.MapInput("\r", "\n"));
        Assert.Equal("a", SerialConsole.MapInput("a", "\n"));
        Assert.Equal("\r\n", SerialConsole.ReadTerminator(JsonDocument.Parse("""{"terminator":{"label":"CRLF","value":"\r\n"}}""").RootElement));
    }

    [Fact]
    public void TerminalLookMapsAmberAndGreenWithoutLosingIntensity()
    {
        Assert.Equal(TerminalPhosphor.Amber, TerminalLook.Parse("amber"));
        Assert.Equal(TerminalPhosphor.Green, TerminalLook.Parse("GREEN"));
        Assert.Equal(TerminalPhosphor.Color, TerminalLook.Parse("nope"));
        var amber = TerminalLook.Resolve(TerminalPhosphor.Amber, TerminalLook.Ansi16(1), foreground: true, bold: false, dim: false);
        var green = TerminalLook.Resolve(TerminalPhosphor.Green, 0, foreground: true, bold: true, dim: false);
        Assert.True(amber.R > amber.B);
        Assert.True(green.G > green.R);
    }

    [Fact]
    public void TerminalKeysEncodeEnterArrowsAndControlC()
    {
        Assert.Equal(new byte[] { 0x0D }, TerminalKeys.FromKey(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.None, false));
        Assert.Equal("\x1b[A"u8.ToArray(), TerminalKeys.FromKey(System.Windows.Input.Key.Up, System.Windows.Input.ModifierKeys.None, false));
        Assert.Equal("\x1bOA"u8.ToArray(), TerminalKeys.FromKey(System.Windows.Input.Key.Up, System.Windows.Input.ModifierKeys.None, true));
        Assert.Equal(new byte[] { 0x03 }, TerminalKeys.FromKey(System.Windows.Input.Key.C, System.Windows.Input.ModifierKeys.Control, false));
        Assert.Null(TerminalKeys.FromKey(System.Windows.Input.Key.C, System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift, false));
    }

    private static short[] Tone(int samples, int rate)
    {
        var pcm = new short[samples];
        for (var i = 0; i < samples; i++)
            pcm[i] = (short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 8000);
        return pcm;
    }
}
