using System.Text;
using System.Windows.Input;

namespace JetKVM.Desktop.Native;

/// <summary>Turns WPF keys into xterm-style byte sequences. Text contents are never logged.</summary>
internal static class TerminalKeys
{
    public static byte[]? FromKey(Key key, ModifierKeys modifiers, bool applicationCursor)
    {
        var ctrl = modifiers.HasFlag(ModifierKeys.Control);
        var alt = modifiers.HasFlag(ModifierKeys.Alt);
        var shift = modifiers.HasFlag(ModifierKeys.Shift);

        if (ctrl && shift && key is Key.C or Key.V) return null;

        if (ctrl && !alt && key is >= Key.A and <= Key.Z)
            return [(byte)(key - Key.A + 1)];
        if (ctrl && key == Key.Space) return [0];
        if (ctrl && key == Key.OemOpenBrackets) return [0x1B];
        if (ctrl && key == Key.Oem5) return [0x1C];
        if (ctrl && key == Key.OemCloseBrackets) return [0x1D];

        var special = key switch
        {
            Key.Enter or Key.Return => "\r",
            Key.Back => "\x7f",
            Key.Tab => shift ? "\x1b[Z" : "\t",
            Key.Escape => "\x1b",
            Key.Up => Cursor('A', applicationCursor, modifiers),
            Key.Down => Cursor('B', applicationCursor, modifiers),
            Key.Right => Cursor('C', applicationCursor, modifiers),
            Key.Left => Cursor('D', applicationCursor, modifiers),
            Key.Home => applicationCursor && modifiers == ModifierKeys.None ? "\x1bOH" : Modified("\x1b[H", modifiers, 'H'),
            Key.End => applicationCursor && modifiers == ModifierKeys.None ? "\x1bOF" : Modified("\x1b[F", modifiers, 'F'),
            Key.Insert => Tilde(2, modifiers),
            Key.Delete => Tilde(3, modifiers),
            Key.PageUp => Tilde(5, modifiers),
            Key.PageDown => Tilde(6, modifiers),
            Key.F1 => "\x1bOP",
            Key.F2 => "\x1bOQ",
            Key.F3 => "\x1bOR",
            Key.F4 => "\x1bOS",
            Key.F5 => "\x1b[15~",
            Key.F6 => "\x1b[17~",
            Key.F7 => "\x1b[18~",
            Key.F8 => "\x1b[19~",
            Key.F9 => "\x1b[20~",
            Key.F10 => "\x1b[21~",
            Key.F11 => "\x1b[23~",
            Key.F12 => "\x1b[24~",
            _ => null,
        };
        if (special == null) return null;
        var bytes = Encoding.UTF8.GetBytes(special);
        return alt ? PrefixEscape(bytes) : bytes;
    }

    public static byte[] FromText(string text, ModifierKeys modifiers)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var bytes = Encoding.UTF8.GetBytes(text);
        return modifiers.HasFlag(ModifierKeys.Alt) ? PrefixEscape(bytes) : bytes;
    }

    public static byte[] Paste(string text, bool bracketed)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\n', '\r');
        if (!bracketed) return Encoding.UTF8.GetBytes(normalized);
        return Encoding.UTF8.GetBytes("\x1b[200~" + normalized + "\x1b[201~");
    }

    private static string Cursor(char letter, bool application, ModifierKeys modifiers)
    {
        if (modifiers == ModifierKeys.None)
            return application ? $"\x1bO{letter}" : $"\x1b[{letter}";
        return $"\x1b[1;{ModifierCode(modifiers)}{letter}";
    }

    private static string Modified(string plain, ModifierKeys modifiers, char letter) =>
        modifiers == ModifierKeys.None ? plain : $"\x1b[1;{ModifierCode(modifiers)}{letter}";

    private static string Tilde(int code, ModifierKeys modifiers) =>
        modifiers == ModifierKeys.None ? $"\x1b[{code}~" : $"\x1b[{code};{ModifierCode(modifiers)}~";

    private static int ModifierCode(ModifierKeys modifiers)
    {
        var n = 1;
        if (modifiers.HasFlag(ModifierKeys.Shift)) n += 1;
        if (modifiers.HasFlag(ModifierKeys.Alt)) n += 2;
        if (modifiers.HasFlag(ModifierKeys.Control)) n += 4;
        return n;
    }

    private static byte[] PrefixEscape(byte[] bytes)
    {
        var prefixed = new byte[bytes.Length + 1];
        prefixed[0] = 0x1B;
        Buffer.BlockCopy(bytes, 0, prefixed, 1, bytes.Length);
        return prefixed;
    }
}
