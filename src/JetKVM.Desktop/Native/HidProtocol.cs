using System.Windows.Input;

namespace JetKVM.Desktop.Native;

/// <summary>JetKVM HID RPC binary messages and USB HID usages.</summary>
public static class HidProtocol
{
    public const byte Handshake = 0x01;
    public const byte KeyboardReport = 0x02;
    public const byte PointerReport = 0x03;
    public const byte WheelReport = 0x04;
    public const byte KeypressReport = 0x05;
    public const byte MouseReport = 0x06;
    public const byte CancelKeyboardMacro = 0x08;
    public const byte KeepAlive = 0x09;
    public const byte TypeText = 0x0A;
    public const byte KeyboardLedState = 0x32;
    public const byte KeyboardMacroState = 0x34;
    public const byte Version = 0x01;
    public const byte TypeTextPaste = 1;
    public const byte TypeTextFirst = 2;
    public const byte TypeTextLast = 4;

    public static readonly Dictionary<string, byte> Keys = new()
    {
        ["KeyA"] = 0x04, ["KeyB"] = 0x05, ["KeyC"] = 0x06, ["KeyD"] = 0x07, ["KeyE"] = 0x08,
        ["KeyF"] = 0x09, ["KeyG"] = 0x0A, ["KeyH"] = 0x0B, ["KeyI"] = 0x0C, ["KeyJ"] = 0x0D,
        ["KeyK"] = 0x0E, ["KeyL"] = 0x0F, ["KeyM"] = 0x10, ["KeyN"] = 0x11, ["KeyO"] = 0x12,
        ["KeyP"] = 0x13, ["KeyQ"] = 0x14, ["KeyR"] = 0x15, ["KeyS"] = 0x16, ["KeyT"] = 0x17,
        ["KeyU"] = 0x18, ["KeyV"] = 0x19, ["KeyW"] = 0x1A, ["KeyX"] = 0x1B, ["KeyY"] = 0x1C,
        ["KeyZ"] = 0x1D,
        ["Digit1"] = 0x1E, ["Digit2"] = 0x1F, ["Digit3"] = 0x20, ["Digit4"] = 0x21, ["Digit5"] = 0x22,
        ["Digit6"] = 0x23, ["Digit7"] = 0x24, ["Digit8"] = 0x25, ["Digit9"] = 0x26, ["Digit0"] = 0x27,
        ["Enter"] = 0x28, ["Escape"] = 0x29, ["Backspace"] = 0x2A, ["Tab"] = 0x2B, ["Space"] = 0x2C,
        ["Minus"] = 0x2D, ["Equal"] = 0x2E, ["BracketLeft"] = 0x2F, ["BracketRight"] = 0x30,
        ["Backslash"] = 0x31, ["Semicolon"] = 0x33, ["Quote"] = 0x34, ["Backquote"] = 0x35,
        ["Comma"] = 0x36, ["Period"] = 0x37, ["Slash"] = 0x38, ["CapsLock"] = 0x39,
        ["F1"] = 0x3A, ["F2"] = 0x3B, ["F3"] = 0x3C, ["F4"] = 0x3D, ["F5"] = 0x3E, ["F6"] = 0x3F,
        ["F7"] = 0x40, ["F8"] = 0x41, ["F9"] = 0x42, ["F10"] = 0x43, ["F11"] = 0x44, ["F12"] = 0x45,
        ["PrintScreen"] = 0x46, ["ScrollLock"] = 0x47, ["Pause"] = 0x48, ["Insert"] = 0x49,
        ["Home"] = 0x4A, ["PageUp"] = 0x4B, ["Delete"] = 0x4C, ["End"] = 0x4D, ["PageDown"] = 0x4E,
        ["ArrowRight"] = 0x4F, ["ArrowLeft"] = 0x50, ["ArrowDown"] = 0x51, ["ArrowUp"] = 0x52,
        ["NumLock"] = 0x53, ["NumpadDivide"] = 0x54, ["NumpadMultiply"] = 0x55, ["NumpadSubtract"] = 0x56,
        ["NumpadAdd"] = 0x57, ["NumpadEnter"] = 0x58, ["Numpad1"] = 0x59, ["Numpad2"] = 0x5A,
        ["Numpad3"] = 0x5B, ["Numpad4"] = 0x5C, ["Numpad5"] = 0x5D, ["Numpad6"] = 0x5E, ["Numpad7"] = 0x5F,
        ["Numpad8"] = 0x60, ["Numpad9"] = 0x61, ["Numpad0"] = 0x62, ["NumpadDecimal"] = 0x63,
        ["IntlBackslash"] = 0x64, ["ContextMenu"] = 0x65, ["Power"] = 0x66,
    };

    public static readonly Dictionary<string, byte> Modifiers = new()
    {
        ["ControlLeft"] = 0x01, ["ShiftLeft"] = 0x02, ["AltLeft"] = 0x04, ["MetaLeft"] = 0x08,
        ["ControlRight"] = 0x10, ["ShiftRight"] = 0x20, ["AltRight"] = 0x40, ["MetaRight"] = 0x80,
    };

    public static string? CodeFromKey(Key key, Key systemKey)
    {
        var k = key == Key.System ? systemKey : key;
        return k switch
        {
            Key.A => "KeyA", Key.B => "KeyB", Key.C => "KeyC", Key.D => "KeyD", Key.E => "KeyE",
            Key.F => "KeyF", Key.G => "KeyG", Key.H => "KeyH", Key.I => "KeyI", Key.J => "KeyJ",
            Key.K => "KeyK", Key.L => "KeyL", Key.M => "KeyM", Key.N => "KeyN", Key.O => "KeyO",
            Key.P => "KeyP", Key.Q => "KeyQ", Key.R => "KeyR", Key.S => "KeyS", Key.T => "KeyT",
            Key.U => "KeyU", Key.V => "KeyV", Key.W => "KeyW", Key.X => "KeyX", Key.Y => "KeyY",
            Key.Z => "KeyZ",
            Key.D1 => "Digit1", Key.D2 => "Digit2", Key.D3 => "Digit3", Key.D4 => "Digit4", Key.D5 => "Digit5",
            Key.D6 => "Digit6", Key.D7 => "Digit7", Key.D8 => "Digit8", Key.D9 => "Digit9", Key.D0 => "Digit0",
            Key.Enter or Key.Return => "Enter",
            Key.Escape => "Escape",
            Key.Back => "Backspace",
            Key.Tab => "Tab",
            Key.Space => "Space",
            Key.OemMinus => "Minus",
            Key.OemPlus => "Equal",
            Key.OemOpenBrackets => "BracketLeft",
            Key.OemCloseBrackets => "BracketRight",
            Key.OemPipe or Key.OemBackslash => "Backslash",
            Key.OemSemicolon => "Semicolon",
            Key.OemQuotes => "Quote",
            Key.OemTilde => "Backquote",
            Key.OemComma => "Comma",
            Key.OemPeriod => "Period",
            Key.OemQuestion => "Slash",
            Key.CapsLock => "CapsLock",
            Key.F1 => "F1", Key.F2 => "F2", Key.F3 => "F3", Key.F4 => "F4", Key.F5 => "F5", Key.F6 => "F6",
            Key.F7 => "F7", Key.F8 => "F8", Key.F9 => "F9", Key.F10 => "F10", Key.F11 => "F11", Key.F12 => "F12",
            Key.PrintScreen or Key.Snapshot => "PrintScreen",
            Key.Scroll => "ScrollLock",
            Key.Pause => "Pause",
            Key.Insert => "Insert",
            Key.Home => "Home",
            Key.PageUp => "PageUp",
            Key.Delete => "Delete",
            Key.End => "End",
            Key.PageDown => "PageDown",
            Key.Right => "ArrowRight",
            Key.Left => "ArrowLeft",
            Key.Down => "ArrowDown",
            Key.Up => "ArrowUp",
            Key.NumLock => "NumLock",
            Key.Divide => "NumpadDivide",
            Key.Multiply => "NumpadMultiply",
            Key.Subtract => "NumpadSubtract",
            Key.Add => "NumpadAdd",
            Key.NumPad1 => "Numpad1", Key.NumPad2 => "Numpad2", Key.NumPad3 => "Numpad3",
            Key.NumPad4 => "Numpad4", Key.NumPad5 => "Numpad5", Key.NumPad6 => "Numpad6",
            Key.NumPad7 => "Numpad7", Key.NumPad8 => "Numpad8", Key.NumPad9 => "Numpad9",
            Key.NumPad0 => "Numpad0",
            Key.Decimal => "NumpadDecimal",
            Key.LeftCtrl => "ControlLeft",
            Key.RightCtrl => "ControlRight",
            Key.LeftShift => "ShiftLeft",
            Key.RightShift => "ShiftRight",
            Key.LeftAlt => "AltLeft",
            Key.RightAlt => "AltRight",
            Key.LWin => "MetaLeft",
            Key.RWin => "MetaRight",
            Key.Apps => "ContextMenu",
            _ => null,
        };
    }

    public static byte[] HandshakeMessage() => [Handshake, Version];

    public static byte[] Keypress(byte hid, bool press) => [KeypressReport, hid, press ? (byte)1 : (byte)0];

    public static byte[] Pointer(int x, int y, byte buttons)
    {
        x = Math.Clamp(x, 0, 32767);
        y = Math.Clamp(y, 0, 32767);
        return
        [
            PointerReport,
            (byte)(x >> 24), (byte)(x >> 16), (byte)(x >> 8), (byte)x,
            (byte)(y >> 24), (byte)(y >> 16), (byte)(y >> 8), (byte)y,
            buttons,
        ];
    }

    public static byte[] Wheel(sbyte dy, sbyte dx) => [WheelReport, (byte)dy, (byte)dx];

    public static byte[] Mouse(sbyte dx, sbyte dy, byte buttons) => [MouseReport, (byte)dx, (byte)dy, buttons];

    /// <summary>Split a relative move into HID int8 steps. A zero move still yields one button report.</summary>
    public static IEnumerable<(sbyte Dx, sbyte Dy)> RelativeSteps(int dx, int dy)
    {
        if (dx == 0 && dy == 0)
        {
            yield return (0, 0);
            yield break;
        }
        while (dx != 0 || dy != 0)
        {
            var stepX = (sbyte)Math.Clamp(dx, -127, 127);
            var stepY = (sbyte)Math.Clamp(dy, -127, 127);
            yield return (stepX, stepY);
            dx -= stepX;
            dy -= stepY;
        }
    }

    public static byte[] KeepAliveMessage() => [KeepAlive];

    public static byte[] KeyboardReset() => [KeyboardReport, 0, 0, 0, 0, 0, 0, 0];

    public static byte[] CancelMacroMessage() => [CancelKeyboardMacro];

    /// <summary>Device-side typing. Paste pieces use flags so a long clipboard can be chunked.</summary>
    public static byte[] TypeTextMessage(string text, byte flags, byte run, ushort delayMs)
    {
        var utf8 = System.Text.Encoding.UTF8.GetBytes(text);
        var msg = new byte[5 + utf8.Length];
        msg[0] = TypeText;
        msg[1] = flags;
        msg[2] = run;
        msg[3] = (byte)(delayMs >> 8);
        msg[4] = (byte)delayMs;
        Buffer.BlockCopy(utf8, 0, msg, 5, utf8.Length);
        return msg;
    }

    public static byte[] FileChunk(uint transferId, ReadOnlySpan<byte> data)
    {
        var msg = new byte[4 + data.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(msg, transferId);
        data.CopyTo(msg.AsSpan(4));
        return msg;
    }

    /// <summary>OS Services file.drop names: one path component, no separators or controls.</summary>
    public static bool IsGuestFileName(string name)
    {
        if (string.IsNullOrEmpty(name) || name is "." or "..") return false;
        foreach (var c in name)
        {
            if (c is '/' or '\\' || c <= 0x1F || (c >= 0x7F && c <= 0x9F))
                return false;
        }
        return true;
    }
}
