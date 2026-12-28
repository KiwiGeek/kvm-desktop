using System.Text.Json;
using System.Text.Json.Nodes;

namespace JetKVM.Desktop.Native;

/// <summary>USB mouse devices reported by getUsbDevices. Extra fields are kept for setUsbDevices.</summary>
internal sealed class UsbMouseDevices
{
    public bool Absolute { get; init; }
    public bool Relative { get; init; }
    public JsonObject Raw { get; init; } = new();

    public bool RelativeOnly => Relative && !Absolute;

    public static bool TryParse(JsonElement element, out UsbMouseDevices devices)
    {
        devices = new UsbMouseDevices();
        if (element.ValueKind != JsonValueKind.Object) return false;
        if (!element.TryGetProperty("absolute_mouse", out _) && !element.TryGetProperty("relative_mouse", out _))
            return false;
        var raw = JsonNode.Parse(element.GetRawText()) as JsonObject ?? new JsonObject();
        devices = new UsbMouseDevices
        {
            Absolute = Flag(element, "absolute_mouse"),
            Relative = Flag(element, "relative_mouse"),
            Raw = raw,
        };
        return true;
    }

    public JsonObject WithMice(bool absolute, bool relative)
    {
        var copy = JsonNode.Parse(Raw.ToJsonString()) as JsonObject ?? new JsonObject();
        copy["absolute_mouse"] = absolute;
        copy["relative_mouse"] = relative;
        return copy;
    }

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
