namespace JetKVM.Desktop.Input;

/// <summary>
/// Maps Windows scan codes / virtual keys to DOM KeyboardEvent.code and .key values,
/// the same physical-key naming Chromium uses (the JetKVM web UI keys off event.code).
/// </summary>
internal static class KeyCodes
{
    public const int VK_TAB = 0x09;
    public const int VK_RETURN = 0x0D;
    public const int VK_SHIFT = 0x10;
    public const int VK_CONTROL = 0x11;
    public const int VK_MENU = 0x12;
    public const int VK_PAUSE = 0x13;
    public const int VK_ESCAPE = 0x1B;
    public const int VK_SPACE = 0x20;
    public const int VK_SNAPSHOT = 0x2C;
    public const int VK_DELETE = 0x2E;
    public const int VK_LWIN = 0x5B;
    public const int VK_RWIN = 0x5C;
    public const int VK_F4 = 0x73;
    public const int VK_NUMLOCK = 0x90;
    public const int VK_LSHIFT = 0xA0;
    public const int VK_RSHIFT = 0xA1;
    public const int VK_LCONTROL = 0xA2;
    public const int VK_RCONTROL = 0xA3;
    public const int VK_LMENU = 0xA4;
    public const int VK_RMENU = 0xA5;

    private static readonly Dictionary<int, string> Normal = new()
    {
        [0x01] = "Escape", [0x02] = "Digit1", [0x03] = "Digit2", [0x04] = "Digit3", [0x05] = "Digit4",
        [0x06] = "Digit5", [0x07] = "Digit6", [0x08] = "Digit7", [0x09] = "Digit8", [0x0A] = "Digit9",
        [0x0B] = "Digit0", [0x0C] = "Minus", [0x0D] = "Equal", [0x0E] = "Backspace", [0x0F] = "Tab",
        [0x10] = "KeyQ", [0x11] = "KeyW", [0x12] = "KeyE", [0x13] = "KeyR", [0x14] = "KeyT",
        [0x15] = "KeyY", [0x16] = "KeyU", [0x17] = "KeyI", [0x18] = "KeyO", [0x19] = "KeyP",
        [0x1A] = "BracketLeft", [0x1B] = "BracketRight", [0x1C] = "Enter", [0x1D] = "ControlLeft",
        [0x1E] = "KeyA", [0x1F] = "KeyS", [0x20] = "KeyD", [0x21] = "KeyF", [0x22] = "KeyG",
        [0x23] = "KeyH", [0x24] = "KeyJ", [0x25] = "KeyK", [0x26] = "KeyL", [0x27] = "Semicolon",
        [0x28] = "Quote", [0x29] = "Backquote", [0x2A] = "ShiftLeft", [0x2B] = "Backslash",
        [0x2C] = "KeyZ", [0x2D] = "KeyX", [0x2E] = "KeyC", [0x2F] = "KeyV", [0x30] = "KeyB",
        [0x31] = "KeyN", [0x32] = "KeyM", [0x33] = "Comma", [0x34] = "Period", [0x35] = "Slash",
        [0x36] = "ShiftRight", [0x37] = "NumpadMultiply", [0x38] = "AltLeft", [0x39] = "Space",
        [0x3A] = "CapsLock", [0x3B] = "F1", [0x3C] = "F2", [0x3D] = "F3", [0x3E] = "F4",
        [0x3F] = "F5", [0x40] = "F6", [0x41] = "F7", [0x42] = "F8", [0x43] = "F9", [0x44] = "F10",
        [0x46] = "ScrollLock", [0x47] = "Numpad7", [0x48] = "Numpad8", [0x49] = "Numpad9",
        [0x4A] = "NumpadSubtract", [0x4B] = "Numpad4", [0x4C] = "Numpad5", [0x4D] = "Numpad6",
        [0x4E] = "NumpadAdd", [0x4F] = "Numpad1", [0x50] = "Numpad2", [0x51] = "Numpad3",
        [0x52] = "Numpad0", [0x53] = "NumpadDecimal", [0x56] = "IntlBackslash", [0x57] = "F11",
        [0x58] = "F12", [0x59] = "NumpadEqual", [0x64] = "F13", [0x65] = "F14", [0x66] = "F15",
        [0x67] = "F16", [0x68] = "F17", [0x69] = "F18", [0x6A] = "F19", [0x6B] = "F20",
        [0x6C] = "F21", [0x6D] = "F22", [0x6E] = "F23", [0x70] = "KanaMode", [0x73] = "IntlRo",
        [0x76] = "F24", [0x79] = "Convert", [0x7B] = "NonConvert", [0x7D] = "IntlYen", [0x7E] = "NumpadComma",
    };

    private static readonly Dictionary<int, string> Extended = new()
    {
        [0x10] = "MediaTrackPrevious", [0x19] = "MediaTrackNext", [0x1C] = "NumpadEnter",
        [0x1D] = "ControlRight", [0x20] = "AudioVolumeMute", [0x22] = "MediaPlayPause",
        [0x24] = "MediaStop", [0x2E] = "AudioVolumeDown", [0x30] = "AudioVolumeUp",
        [0x35] = "NumpadDivide", [0x37] = "PrintScreen", [0x38] = "AltRight", [0x45] = "NumLock",
        [0x47] = "Home", [0x48] = "ArrowUp", [0x49] = "PageUp", [0x4B] = "ArrowLeft",
        [0x4D] = "ArrowRight", [0x4F] = "End", [0x50] = "ArrowDown", [0x51] = "PageDown",
        [0x52] = "Insert", [0x53] = "Delete", [0x5B] = "MetaLeft", [0x5C] = "MetaRight",
        [0x5D] = "ContextMenu", [0x5E] = "Power",
    };

    /// <summary>Fallbacks for keys whose scan code is ambiguous or synthesized (0).</summary>
    private static readonly Dictionary<int, string> ByVirtualKey = new()
    {
        [VK_PAUSE] = "Pause", [VK_NUMLOCK] = "NumLock", [VK_SNAPSHOT] = "PrintScreen",
        [VK_LWIN] = "MetaLeft", [VK_RWIN] = "MetaRight", [VK_LSHIFT] = "ShiftLeft",
        [VK_RSHIFT] = "ShiftRight", [VK_LCONTROL] = "ControlLeft", [VK_RCONTROL] = "ControlRight",
        [VK_LMENU] = "AltLeft", [VK_RMENU] = "AltRight", [VK_TAB] = "Tab", [VK_ESCAPE] = "Escape",
        [VK_SPACE] = "Space", [VK_RETURN] = "Enter", [VK_DELETE] = "Delete", [VK_F4] = "F4",
        [0x08] = "Backspace", [0x21] = "PageUp", [0x22] = "PageDown", [0x23] = "End", [0x24] = "Home",
        [0x25] = "ArrowLeft", [0x26] = "ArrowUp", [0x27] = "ArrowRight", [0x28] = "ArrowDown",
        [0x2D] = "Insert", [0x5D] = "ContextMenu",
    };

    private static readonly Dictionary<string, string> NamedKeys = new()
    {
        ["Escape"] = "Escape", ["Backspace"] = "Backspace", ["Tab"] = "Tab", ["Enter"] = "Enter",
        ["NumpadEnter"] = "Enter", ["ControlLeft"] = "Control", ["ControlRight"] = "Control",
        ["ShiftLeft"] = "Shift", ["ShiftRight"] = "Shift", ["AltLeft"] = "Alt", ["AltRight"] = "Alt",
        ["MetaLeft"] = "Meta", ["MetaRight"] = "Meta", ["Space"] = " ", ["CapsLock"] = "CapsLock",
        ["ScrollLock"] = "ScrollLock", ["NumLock"] = "NumLock", ["Pause"] = "Pause",
        ["PrintScreen"] = "PrintScreen", ["Insert"] = "Insert", ["Delete"] = "Delete", ["Home"] = "Home",
        ["End"] = "End", ["PageUp"] = "PageUp", ["PageDown"] = "PageDown", ["ArrowUp"] = "ArrowUp",
        ["ArrowDown"] = "ArrowDown", ["ArrowLeft"] = "ArrowLeft", ["ArrowRight"] = "ArrowRight",
        ["ContextMenu"] = "ContextMenu", ["Power"] = "Power", ["AudioVolumeMute"] = "AudioVolumeMute",
        ["AudioVolumeDown"] = "AudioVolumeDown", ["AudioVolumeUp"] = "AudioVolumeUp",
        ["MediaPlayPause"] = "MediaPlayPause", ["MediaStop"] = "MediaStop",
        ["MediaTrackNext"] = "MediaTrackNext", ["MediaTrackPrevious"] = "MediaTrackPrevious",
    };

    public static string? ToCode(int vk, int scanCode, bool extended)
    {
        // Pause/NumLock share scan code 0x45; trust the VK for those and for injected (scan 0) events.
        if (vk is VK_PAUSE or VK_NUMLOCK || scanCode == 0)
            return ByVirtualKey.GetValueOrDefault(vk);
        var table = extended ? Extended : Normal;
        return table.TryGetValue(scanCode, out var code) ? code : ByVirtualKey.GetValueOrDefault(vk);
    }

    public static string ToKey(string code, int vk, bool shift)
    {
        if (NamedKeys.TryGetValue(code, out var named)) return named;
        if (code.Length == 2 && code[0] == 'F' && char.IsDigit(code[1])) return code;
        if (code.StartsWith('F') && code.Length == 3 && char.IsDigit(code[1])) return code;
        var ch = (char)(NativeMethods.MapVirtualKey((uint)vk, NativeMethods.MAPVK_VK_TO_CHAR) & 0xFFFF);
        if (ch == 0) return "Unidentified";
        return shift ? char.ToUpperInvariant(ch).ToString() : char.ToLowerInvariant(ch).ToString();
    }

    public static bool IsModifier(int vk) => vk is VK_SHIFT or VK_CONTROL or VK_MENU or VK_LSHIFT or VK_RSHIFT
        or VK_LCONTROL or VK_RCONTROL or VK_LMENU or VK_RMENU or VK_LWIN or VK_RWIN;
}
