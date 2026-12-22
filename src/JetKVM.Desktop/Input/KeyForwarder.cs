namespace JetKVM.Desktop.Input;

/// <summary>A key event to replay inside the JetKVM page as a DOM KeyboardEvent.</summary>
public sealed record ForwardedKey(string Type, string Code, string Key, bool Ctrl, bool Shift, bool Alt, bool Repeat);

public enum HostHotkey
{
    ToggleFullscreen,   // Ctrl+Alt+Enter
    ToggleMouseCapture, // Ctrl+Alt+M
    SendCtrlAltDel,     // Ctrl+Alt+End (same as Remote Desktop)
    ReleaseInput,       // Ctrl+Alt+Home: release mouse capture / leave full screen
}

/// <summary>
/// Decides, per key, whether it should be left alone (the WebView receives it normally) or
/// swallowed and replayed inside the page.
///
/// Ordinary typing is left alone. When a shortcut Windows would steal starts (Win, Alt+Tab,
/// Alt+Esc, Alt+Space, Alt+F4, Ctrl+Esc, Ctrl+Shift+Esc, PrintScreen) we enter "forward mode":
/// every key pressed from then on is swallowed and replayed in order, until all of them are
/// released. Keys pressed before forward mode keep flowing natively so Windows' key state
/// never desyncs (a swallowed key-up would leave e.g. Alt stuck down for the whole system).
/// </summary>
public sealed class KeyForwarder
{
    private readonly HashSet<int> _native = [];
    private readonly HashSet<int> _forwarded = [];
    private readonly Dictionary<int, string> _forwardedCodes = [];
    private readonly HashSet<int> _hotkeyKeys = [];
    private bool _forwardMode;

    /// <summary>True when system shortcuts should go to the target right now.</summary>
    public Func<bool> CaptureEnabled { get; set; } = () => true;

    /// <summary>Replays a key inside the page.</summary>
    public Action<ForwardedKey> Forward { get; set; } = _ => { };

    /// <summary>Handles a host hotkey; return false to let the key through instead.</summary>
    public Func<HostHotkey, bool> OnHotkey { get; set; } = _ => false;

    public bool IsForwarding => _forwardMode;

    public bool OnKey(RawKey e)
    {
        var vk = e.Vk;
        var down = !e.Up;

        // Host hotkeys swallow both their key-down and the matching key-up.
        if (!down && _hotkeyKeys.Remove(vk)) return true;
        if (down && _hotkeyKeys.Contains(vk)) return true;
        if (down && !_forwarded.Contains(vk) && !_native.Contains(vk) && CtrlHeld() && AltHeld() && !WinHeld())
        {
            HostHotkey? hk = vk switch
            {
                KeyCodes.VK_RETURN => HostHotkey.ToggleFullscreen,
                0x4D /* M */ => HostHotkey.ToggleMouseCapture,
                0x23 /* End */ => HostHotkey.SendCtrlAltDel,
                0x24 /* Home */ => HostHotkey.ReleaseInput,
                _ => null,
            };
            if (hk is { } h && OnHotkey(h))
            {
                _hotkeyKeys.Add(vk);
                return true;
            }
        }

        if (!down)
        {
            if (_forwarded.Remove(vk))
            {
                Send(vk, e, "keyup", repeat: false);
                _forwardedCodes.Remove(vk);
                if (_forwarded.Count == 0) _forwardMode = false;
                return true;
            }
            _native.Remove(vk);
            return false;
        }

        if (_forwarded.Contains(vk))
        {
            Send(vk, e, "keydown", repeat: true);
            return true;
        }
        if (_native.Contains(vk)) return false; // auto-repeat of a natively delivered key

        var capture = CaptureEnabled();
        if (!_forwardMode && capture && IsSystemShortcut(vk))
            _forwardMode = true;

        if (_forwardMode && capture)
        {
            _forwarded.Add(vk);
            Send(vk, e, "keydown", repeat: false);
            return true;
        }

        _native.Add(vk);
        return false;
    }

    /// <summary>Releases everything we forwarded (e.g. when the window loses focus).</summary>
    public void Reset()
    {
        foreach (var vk in _forwarded.ToList())
            if (_forwardedCodes.TryGetValue(vk, out var code))
                Forward(new ForwardedKey("keyup", code, KeyCodes.ToKey(code, vk, false), false, false, false, false));
        _forwarded.Clear();
        _forwardedCodes.Clear();
        _native.Clear();
        _hotkeyKeys.Clear();
        _forwardMode = false;
    }

    private void Send(int vk, RawKey e, string type, bool repeat)
    {
        if (!_forwardedCodes.TryGetValue(vk, out var code))
        {
            code = KeyCodes.ToCode(vk, e.ScanCode, e.Extended) ?? "";
            if (code.Length == 0) return; // unmappable key: swallow silently
            _forwardedCodes[vk] = code;
        }
        var shift = ShiftHeld();
        Forward(new ForwardedKey(type, code, KeyCodes.ToKey(code, vk, shift), CtrlHeld(), shift, AltHeld(), repeat));
    }

    private bool IsSystemShortcut(int vk)
    {
        if (vk is KeyCodes.VK_LWIN or KeyCodes.VK_RWIN or KeyCodes.VK_SNAPSHOT) return true;
        if (AltHeld() && vk is KeyCodes.VK_TAB or KeyCodes.VK_ESCAPE or KeyCodes.VK_SPACE or KeyCodes.VK_F4) return true;
        if (CtrlHeld() && vk == KeyCodes.VK_ESCAPE) return true;
        return false;
    }

    private bool Held(params int[] vks)
    {
        foreach (var vk in vks)
        {
            if (_forwarded.Contains(vk)) return true;
            if ((NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0) return true;
        }
        return false;
    }

    private bool CtrlHeld() => Held(KeyCodes.VK_LCONTROL, KeyCodes.VK_RCONTROL);
    private bool AltHeld() => Held(KeyCodes.VK_LMENU, KeyCodes.VK_RMENU);
    private bool ShiftHeld() => Held(KeyCodes.VK_LSHIFT, KeyCodes.VK_RSHIFT);
    private bool WinHeld() => Held(KeyCodes.VK_LWIN, KeyCodes.VK_RWIN);
}
