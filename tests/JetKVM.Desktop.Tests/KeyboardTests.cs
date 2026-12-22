using JetKVM.Desktop.Input;

namespace JetKVM.Desktop.Tests;

public class KeyCodesTests
{
    [Theory]
    [InlineData(0x5B, 0x5B, true, "MetaLeft")]
    [InlineData(0x5C, 0x5C, true, "MetaRight")]
    [InlineData(0x41, 0x1E, false, "KeyA")]
    [InlineData(0x0D, 0x1C, false, "Enter")]
    [InlineData(0x0D, 0x1C, true, "NumpadEnter")]
    [InlineData(0xA3, 0x1D, true, "ControlRight")]
    [InlineData(0x2E, 0x53, true, "Delete")]
    [InlineData(0x6E, 0x53, false, "NumpadDecimal")]
    [InlineData(0x2C, 0x37, true, "PrintScreen")]
    [InlineData(0x13, 0x45, false, "Pause")]
    [InlineData(0x90, 0x45, true, "NumLock")]
    [InlineData(0x09, 0x00, false, "Tab")] // injected key without scan code
    public void MapsToDomCodes(int vk, int scan, bool extended, string code) =>
        Assert.Equal(code, KeyCodes.ToCode(vk, scan, extended));

    [Fact]
    public void NamedKeys()
    {
        Assert.Equal("Meta", KeyCodes.ToKey("MetaLeft", 0x5B, false));
        Assert.Equal(" ", KeyCodes.ToKey("Space", 0x20, false));
        Assert.Equal("F11", KeyCodes.ToKey("F11", 0x7A, false));
        Assert.Equal("a", KeyCodes.ToKey("KeyA", 0x41, false));
        Assert.Equal("A", KeyCodes.ToKey("KeyA", 0x41, true));
    }
}

public class KeyForwarderTests
{
    private static RawKey Down(int vk, int scan, bool ext = false) => new(vk, scan, ext, false, false);
    private static RawKey Up(int vk, int scan, bool ext = false) => new(vk, scan, ext, true, false);

    private static (KeyForwarder f, List<ForwardedKey> sent) Create(bool capture = true)
    {
        var sent = new List<ForwardedKey>();
        var f = new KeyForwarder { CaptureEnabled = () => capture, Forward = sent.Add };
        return (f, sent);
    }

    [Fact]
    public void OrdinaryTyping_IsLeftAlone()
    {
        var (f, sent) = Create();
        Assert.False(f.OnKey(Down(0x41, 0x1E)));
        Assert.False(f.OnKey(Up(0x41, 0x1E)));
        Assert.Empty(sent);
    }

    [Fact]
    public void WinCombo_IsSwallowedAndForwardedInOrder()
    {
        var (f, sent) = Create();
        Assert.True(f.OnKey(Down(0x5B, 0x5B, true)));  // Win
        Assert.True(f.IsForwarding);
        Assert.True(f.OnKey(Down(0x45, 0x12)));        // E while Win held
        Assert.True(f.OnKey(Up(0x45, 0x12)));
        Assert.True(f.OnKey(Up(0x5B, 0x5B, true)));
        Assert.False(f.IsForwarding);

        Assert.Equal(
            ["keydown:MetaLeft", "keydown:KeyE", "keyup:KeyE", "keyup:MetaLeft"],
            sent.Select(k => $"{k.Type}:{k.Code}"));

        // Back to normal afterwards.
        Assert.False(f.OnKey(Down(0x41, 0x1E)));
        Assert.False(f.OnKey(Up(0x41, 0x1E)));
        Assert.Equal(4, sent.Count);
    }

    [Fact]
    public void AutoRepeat_IsForwardedAsRepeat()
    {
        var (f, sent) = Create();
        f.OnKey(Down(0x5B, 0x5B, true));
        f.OnKey(Down(0x5B, 0x5B, true));
        Assert.True(sent[1].Repeat);
    }

    [Fact]
    public void KeysHeldBeforeForwardMode_ReleaseNatively()
    {
        // Shift pressed natively, then Win: the Shift key-up must not be swallowed,
        // otherwise Windows would think Shift is still down.
        var (f, sent) = Create();
        Assert.False(f.OnKey(Down(0xA0, 0x2A)));       // LShift (native)
        Assert.True(f.OnKey(Down(0x5B, 0x5B, true)));  // Win (forwarded)
        Assert.False(f.OnKey(Up(0xA0, 0x2A)));         // LShift up stays native
        Assert.True(f.OnKey(Up(0x5B, 0x5B, true)));
        Assert.Equal(["keydown:MetaLeft", "keyup:MetaLeft"], sent.Select(k => $"{k.Type}:{k.Code}"));
    }

    [Fact]
    public void CaptureDisabled_NothingIsSwallowed()
    {
        var (f, sent) = Create(capture: false);
        Assert.False(f.OnKey(Down(0x5B, 0x5B, true)));
        Assert.False(f.OnKey(Up(0x5B, 0x5B, true)));
        Assert.Empty(sent);
    }

    [Fact]
    public void PrintScreen_IsForwarded()
    {
        var (f, sent) = Create();
        Assert.True(f.OnKey(Down(0x2C, 0x37, true)));
        Assert.True(f.OnKey(Up(0x2C, 0x37, true)));
        Assert.Equal("PrintScreen", sent[0].Code);
    }

    [Fact]
    public void Reset_ReleasesForwardedKeys()
    {
        var (f, sent) = Create();
        f.OnKey(Down(0x5B, 0x5B, true));
        f.Reset();
        Assert.False(f.IsForwarding);
        Assert.Equal(["keydown:MetaLeft", "keyup:MetaLeft"], sent.Select(k => $"{k.Type}:{k.Code}"));
    }
}
