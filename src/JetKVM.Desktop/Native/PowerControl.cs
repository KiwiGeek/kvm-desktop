using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JetKVM.Desktop.Native;

internal static class AccessoryExtension
{
    public const string Atx = "atx-power";
    public const string Dc = "dc-power";
    public const string Serial = "serial-console";

    public static string Describe(string? id) => id switch
    {
        Atx => "ATX Power Control",
        Dc => "DC Power Control",
        Serial => "Serial Console",
        null or "" => "none",
        _ => id,
    };

    public static string MissingMessage(string neededId, string? activeId)
    {
        var needed = Describe(neededId);
        if (string.IsNullOrEmpty(activeId))
            return $"{needed} is not active. Install that accessory on the JetKVM, then turn it on.";
        if (string.Equals(activeId, neededId, StringComparison.Ordinal))
            return "";
        return $"{needed} is not active. The accessory port is using {Describe(activeId)}. Only one accessory can be on at a time.";
    }
}

internal sealed class AtxPowerState
{
    public bool Power { get; init; }
    public bool Hdd { get; init; }
    public bool Responding { get; init; } = true;

    public string Describe()
    {
        var power = Power ? "on" : "off";
        var hdd = Hdd ? "active" : "idle";
        if (!Responding) return $"Power LED {power}, HDD {hdd}. The ATX board is not responding.";
        return $"Power LED {power}, HDD {hdd}.";
    }
}

internal sealed class DcPowerState
{
    public bool IsOn { get; init; }
    public double Voltage { get; init; }
    public double Current { get; init; }
    public double Power { get; init; }
    public int RestoreState { get; init; } = -1;

    public string Describe()
    {
        var state = IsOn ? "on" : "off";
        return $"DC power {state}: {Voltage:0.0} V, {Current:0.00} A, {Power:0.00} W.";
    }
}

internal sealed class WakeOnLanDevice
{
    public string Name { get; init; } = "";
    public string MacAddress { get; init; } = "";
    public string BroadcastIp { get; init; } = "";

    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? MacAddress : $"{Name}  ·  {MacAddress}";
}

internal static class PowerControl
{
    private static readonly Regex MacHex = new("^[0-9A-Fa-f]{12}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static AtxPowerState ParseAtx(JsonElement element) => new()
    {
        Power = DeviceSettingsJson.Flag(element, "power"),
        Hdd = DeviceSettingsJson.Flag(element, "hdd"),
        Responding = element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("responding", out _)
            || DeviceSettingsJson.Flag(element, "responding"),
    };

    public static DcPowerState ParseDc(JsonElement element) => new()
    {
        IsOn = DeviceSettingsJson.Flag(element, "isOn"),
        Voltage = DeviceSettingsJson.Number(element, "voltage"),
        Current = DeviceSettingsJson.Number(element, "current"),
        Power = DeviceSettingsJson.Number(element, "power"),
        RestoreState = (int)DeviceSettingsJson.Number(element, "restoreState", -1),
    };

    public static IReadOnlyList<WakeOnLanDevice> ParseWakeDevices(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array) return [];
        var list = new List<WakeOnLanDevice>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var mac = DeviceSettingsJson.Text(item, "macAddress");
            if (string.IsNullOrWhiteSpace(mac)) continue;
            list.Add(new WakeOnLanDevice
            {
                Name = DeviceSettingsJson.Text(item, "name"),
                MacAddress = mac,
                BroadcastIp = DeviceSettingsJson.Text(item, "broadcastIP"),
            });
        }
        return list;
    }

    public static bool TryNormalizeMac(string? text, out string mac)
    {
        mac = "";
        if (string.IsNullOrWhiteSpace(text)) return false;
        var hex = text.Trim().Replace(":", "").Replace("-", "").Replace(".", "");
        if (!MacHex.IsMatch(hex)) return false;
        try
        {
            var parsed = PhysicalAddress.Parse(hex);
            mac = string.Join(":", parsed.GetAddressBytes().Select(b => b.ToString("x2")));
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static bool TryNormalizeBroadcast(string? text, out string ip)
    {
        ip = "";
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!IPAddress.TryParse(text.Trim(), out var parsed) || parsed.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            return false;
        ip = parsed.ToString();
        return true;
    }
}
