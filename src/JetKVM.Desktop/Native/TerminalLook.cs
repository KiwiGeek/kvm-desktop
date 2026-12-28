using System.Windows.Media;

namespace JetKVM.Desktop.Native;

internal enum TerminalPhosphor
{
    Color,
    Amber,
    Green,
}

/// <summary>Palettes for the retro terminal: normal ANSI colour, amber phosphor, green phosphor.</summary>
internal static class TerminalLook
{
    public static TerminalPhosphor Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "amber" => TerminalPhosphor.Amber,
        "green" => TerminalPhosphor.Green,
        _ => TerminalPhosphor.Color,
    };

    public static string Persist(TerminalPhosphor phosphor) => phosphor switch
    {
        TerminalPhosphor.Amber => "amber",
        TerminalPhosphor.Green => "green",
        _ => "color",
    };

    public static Color Background(TerminalPhosphor phosphor) => phosphor switch
    {
        TerminalPhosphor.Amber => Rgb(0x140E08),
        TerminalPhosphor.Green => Rgb(0x020A04),
        _ => Rgb(0x0B1018),
    };

    public static Color Foreground(TerminalPhosphor phosphor) => phosphor switch
    {
        TerminalPhosphor.Amber => Rgb(0xFFB433),
        TerminalPhosphor.Green => Rgb(0x33FF66),
        _ => Rgb(0xE6EDF7),
    };

    public static Color Cursor(TerminalPhosphor phosphor) => phosphor switch
    {
        TerminalPhosphor.Amber => Rgb(0xFFD089),
        TerminalPhosphor.Green => Rgb(0x9AFFB0),
        _ => Rgb(0xF8FAFC),
    };

    public static Color Glow(TerminalPhosphor phosphor) => phosphor switch
    {
        TerminalPhosphor.Amber => Color.FromArgb(90, 255, 170, 40),
        TerminalPhosphor.Green => Color.FromArgb(90, 40, 255, 90),
        _ => Color.FromArgb(40, 120, 170, 255),
    };

    public static Color Bezel(TerminalPhosphor phosphor) => phosphor switch
    {
        TerminalPhosphor.Amber => Rgb(0x2A1C10),
        TerminalPhosphor.Green => Rgb(0x102016),
        _ => Rgb(0x161C28),
    };

    public static Color Resolve(TerminalPhosphor phosphor, uint color, bool foreground, bool bold, bool dim)
    {
        if (phosphor == TerminalPhosphor.Color)
        {
            var rgb = color == 0 ? Foreground(phosphor) : FromPacked(color);
            if (dim) rgb = Scale(rgb, 0.62);
            else if (bold && foreground) rgb = Lighten(rgb, 0.18);
            return rgb;
        }

        var phosphorColor = foreground ? Foreground(phosphor) : Background(phosphor);
        if (!foreground)
        {
            if (color == 0) return Background(phosphor);
            return Scale(Foreground(phosphor), 0.18);
        }

        var intensity = color == 0 ? 1.0 : Luma(FromPacked(color));
        if (dim) intensity *= 0.55;
        if (bold) intensity = Math.Min(1.0, intensity + 0.18);
        return Scale(phosphorColor, 0.28 + 0.72 * intensity);
    }

    public static uint Ansi16(int index)
    {
        ReadOnlySpan<uint> table =
        [
            0x1E293B, 0xF87171, 0x4ADE80, 0xFACC15, 0x60A5FA, 0xC084FC, 0x22D3EE, 0xCBD5E1,
            0x64748B, 0xFCA5A5, 0x86EFAC, 0xFDE047, 0x93C5FD, 0xD8B4FE, 0x67E8F9, 0xF8FAFC,
        ];
        return table[Math.Clamp(index, 0, 15)];
    }

    public static uint Ansi256(int index)
    {
        index = Math.Clamp(index, 0, 255);
        if (index < 16) return Ansi16(index);
        if (index < 232)
        {
            var n = index - 16;
            var r = n / 36;
            var g = n / 6 % 6;
            var b = n % 6;
            return Pack(Cube(r), Cube(g), Cube(b));
        }
        var gray = (byte)(8 + (index - 232) * 10);
        return Pack(gray, gray, gray);
    }

    public static uint Pack(byte r, byte g, byte b) => (uint)(r << 16 | g << 8 | b);

    public static Color FromPacked(uint rgb) =>
        Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static byte Cube(int n) => (byte)(n == 0 ? 0 : 55 + n * 40);

    private static Color Rgb(uint rgb) => FromPacked(rgb);

    private static double Luma(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    private static Color Scale(Color c, double amount) => Color.FromRgb(
        (byte)Math.Clamp(c.R * amount, 0, 255),
        (byte)Math.Clamp(c.G * amount, 0, 255),
        (byte)Math.Clamp(c.B * amount, 0, 255));

    private static Color Lighten(Color c, double amount) => Color.FromRgb(
        (byte)Math.Clamp(c.R + (255 - c.R) * amount, 0, 255),
        (byte)Math.Clamp(c.G + (255 - c.G) * amount, 0, 255),
        (byte)Math.Clamp(c.B + (255 - c.B) * amount, 0, 255));
}
