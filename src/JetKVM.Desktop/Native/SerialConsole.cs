using System.Text.Json;

namespace JetKVM.Desktop.Native;

/// <summary>
/// Client side of the JetKVM accessory "serial" data channel.
/// Keystrokes go out as {"type":"serial","data":"..."} and output arrives as text or bytes.
/// Serial contents are never logged.
/// </summary>
internal static class SerialConsole
{
    public const string ChannelLabel = "serial";
    public const string DefaultTerminator = "\n";

    public static string Envelope(string data) =>
        JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["type"] = "serial",
            ["data"] = data,
        });

    public static string SizeEnvelope(int rows, int cols) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["type"] = "system",
            ["name"] = "term.size",
            ["data"] = new Dictionary<string, int>
            {
                ["rows"] = Math.Clamp(rows, 1, 512),
                ["cols"] = Math.Clamp(cols, 1, 512),
            },
        });

    public static string MapInput(string text, string terminator)
    {
        if (text == "\r") return string.IsNullOrEmpty(terminator) ? "" : terminator;
        return text;
    }

    public static string ReadTerminator(JsonElement settings)
    {
        if (settings.ValueKind != JsonValueKind.Object) return DefaultTerminator;
        if (!settings.TryGetProperty("terminator", out var terminator) || terminator.ValueKind != JsonValueKind.Object)
            return DefaultTerminator;
        var value = DeviceSettingsJson.Text(terminator, "value");
        return value;
    }

    public static string DescribeSettings(JsonElement settings)
    {
        if (settings.ValueKind != JsonValueKind.Object) return "Serial console";
        var baud = (int)DeviceSettingsJson.Number(settings, "baudRate", 115200);
        var dataBits = (int)DeviceSettingsJson.Number(settings, "dataBits", 8);
        var parity = DeviceSettingsJson.Text(settings, "parity");
        var stop = DeviceSettingsJson.Text(settings, "stopBits");
        var parityLetter = string.IsNullOrEmpty(parity) ? "N" : parity[..1].ToUpperInvariant();
        return $"{baud} {dataBits}{parityLetter}{(string.IsNullOrEmpty(stop) ? "1" : stop)}";
    }
}
