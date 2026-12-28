using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace JetKVM.Desktop.Native;

/// <summary>Reads JetKVM settings JSON. Secret fields are left for the caller and are never logged here.</summary>
internal static class DeviceSettingsJson
{
    public static string Text(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return "";
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => "",
        };
    }

    public static bool Flag(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.True;

    public static double Number(JsonElement element, string name, double fallback = 0)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return fallback;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String
            && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
            return number;
        return fallback;
    }

    public static string StringResult(JsonElement element) =>
        element.ValueKind == JsonValueKind.String ? element.GetString() ?? "" : element.ValueKind == JsonValueKind.Number ? element.GetRawText() : "";

    public static bool BoolResult(JsonElement element) => element.ValueKind == JsonValueKind.True;

    public static IReadOnlyList<(string Id, string Name)> KeyboardLayouts(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array) return [];
        var layouts = new List<(string, string)>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var id = item.GetString() ?? "";
                if (id.Length > 0) layouts.Add((id, id));
                continue;
            }
            if (item.ValueKind != JsonValueKind.Object) continue;
            var layoutId = Text(item, "id");
            if (layoutId.Length == 0) layoutId = Text(item, "layout");
            if (layoutId.Length == 0) continue;
            var name = Text(item, "name");
            layouts.Add((layoutId, name.Length == 0 ? layoutId : name));
        }
        return layouts;
    }

    public static string CurrentKeyboardLayout(JsonElement layout, JsonElement? layoutData)
    {
        var id = StringResult(layout);
        if (id.Length > 0) return id;
        if (layoutData is not { } data) return "";
        if (data.ValueKind == JsonValueKind.String) return data.GetString() ?? "";
        id = Text(data, "id");
        if (id.Length == 0) id = Text(data, "layout");
        return id;
    }

    public static IReadOnlyList<(string Name, string Edid)> EdidPresets(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array) return [];
        var presets = new List<(string, string)>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var edid = Text(item, "edid");
            if (edid.Length == 0) continue;
            var name = Text(item, "name");
            presets.Add((name.Length == 0 ? "EDID" : name, edid));
        }
        return presets;
    }

    public static string NetworkSummary(JsonElement state)
    {
        if (state.ValueKind != JsonValueKind.Object) return "The device did not return network state.";
        var parts = new List<string>();
        var ipv4 = Text(state, "ipv4_address");
        if (ipv4.Length == 0 && state.TryGetProperty("ipv4_addresses", out var addrs) && addrs.ValueKind == JsonValueKind.Array)
            ipv4 = string.Join(", ", addrs.EnumerateArray().Select(a => a.GetString()).Where(a => !string.IsNullOrEmpty(a)));
        if (ipv4.Length > 0) parts.Add(ipv4);
        var mac = Text(state, "mac_address");
        if (mac.Length > 0) parts.Add(mac);
        var host = Text(state, "hostname");
        if (host.Length > 0) parts.Add(host);
        return parts.Count == 0 ? "No address reported." : string.Join(" · ", parts);
    }

    public static JsonObject NetworkSettingsObject(JsonElement settings)
    {
        if (settings.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("The device returned no network settings.");
        return JsonNode.Parse(settings.GetRawText()) as JsonObject
            ?? throw new InvalidOperationException("The device returned no network settings.");
    }

    public static string JoinList(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return "";
        return string.Join(", ", value.EnumerateArray().Select(item => item.GetString()).Where(item => !string.IsNullOrWhiteSpace(item)));
    }

    public static string[] SplitList(string text) =>
        text.Split([',', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static UpdateOffer ParseUpdate(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return new UpdateOffer("", "", "", "", false, "The device returned no update status.");
        var local = element.TryGetProperty("local", out var localEl) ? localEl : default;
        var remote = element.TryGetProperty("remote", out var remoteEl) ? remoteEl : default;
        var app = Text(local, "appVersion");
        var system = Text(local, "systemVersion");
        var nextApp = Text(remote, "appVersion");
        var nextSystem = Text(remote, "systemVersion");
        var available = Flag(element, "appUpdateAvailable") || Flag(element, "systemUpdateAvailable");
        var error = Text(element, "error");
        return new UpdateOffer(app, system, nextApp, nextSystem, available, error);
    }

    public static string VersionSummary(JsonElement element)
    {
        var app = Text(element, "appVersion");
        var system = Text(element, "systemVersion");
        if (app.Length == 0 && system.Length == 0) return "Version unavailable.";
        if (app.Length == 0) return "System " + system;
        if (system.Length == 0) return "App " + app;
        return $"App {app} · system {system}";
    }
}

internal sealed record UpdateOffer(
    string AppVersion,
    string SystemVersion,
    string NextAppVersion,
    string NextSystemVersion,
    bool Available,
    string Error)
{
    public string Describe()
    {
        if (!string.IsNullOrEmpty(Error)) return Error;
        var current = DeviceSettingsJson.VersionSummary(JsonSerializer.SerializeToElement(new
        {
            appVersion = AppVersion,
            systemVersion = SystemVersion,
        }));
        if (!Available) return current + ". This JetKVM is up to date.";
        var next = new List<string>();
        if (NextAppVersion.Length > 0 && NextAppVersion != AppVersion) next.Add("app " + NextAppVersion);
        if (NextSystemVersion.Length > 0 && NextSystemVersion != SystemVersion) next.Add("system " + NextSystemVersion);
        return current + ". Update available" + (next.Count == 0 ? "." : ": " + string.Join(", ", next) + ".");
    }
}
