using JetKVM.Desktop.Core;

namespace JetKVM.Desktop.Views;

/// <summary>
/// Card pictures bundled with the app (Assets/CardArt). They aren't chosen directly: with the card
/// picture on Automatic, a device whose icon has art shows it.
/// </summary>
public sealed record CardArt(string Key, string Label)
{
    public const string Prefix = "builtin:";

    /// <summary>Art is drawn for card backgrounds (dark behind the text), so it can show strongly.</summary>
    public const double DefaultArtOpacity = 0.6;

    /// <summary>People's own pictures can be anything, so they start faint.</summary>
    public const double DefaultPictureOpacity = 0.3;

    /// <summary>One portrait per OS / product icon; <see cref="Key"/> is the icon's key and the file name.</summary>
    public static readonly IReadOnlyList<CardArt> All =
    [
        new("windows", "Windows"),
        new("apple", "macOS / Apple"),
        new("linux", "Linux"),
        new("ubuntu", "Ubuntu"),
        new("debian", "Debian"),
        new("arch", "Arch Linux"),
        new("omarchy", "Omarchy"),
        new("hyprland", "Hyprland"),
        new("endeavouros", "EndeavourOS"),
        new("manjaro", "Manjaro"),
        new("mint", "Linux Mint"),
        new("popos", "Pop!_OS"),
        new("zorin", "Zorin OS"),
        new("elementary", "elementary OS"),
        new("nixos", "NixOS"),
        new("opensuse", "openSUSE"),
        new("redhat", "Red Hat"),
        new("rocky", "Rocky Linux"),
        new("alma", "AlmaLinux"),
        new("centos", "CentOS"),
        new("gentoo", "Gentoo"),
        new("alpine", "Alpine Linux"),
        new("kali", "Kali Linux"),
        new("freebsd", "FreeBSD"),
        new("openbsd", "OpenBSD"),
        new("chromeos", "ChromeOS"),
        new("android", "Android"),
        new("steamdeck", "Steam Deck / SteamOS"),
        new("raspberrypi", "Raspberry Pi"),
        new("proxmox", "Proxmox"),
        new("vmware", "VMware ESXi"),
        new("truenas", "TrueNAS"),
        new("unraid", "Unraid"),
        new("synology", "Synology"),
        new("qnap", "QNAP"),
        new("pfsense", "pfSense"),
        new("opnsense", "OPNsense"),
        new("homeassistant", "Home Assistant"),
    ];
    /// <summary>The value stored in Device.CardImage.</summary>
    public string Reference => Prefix + Key;

    public Uri Uri => new($"pack://application:,,,/Assets/CardArt/{Key}.jpg", UriKind.Absolute);

    public static bool IsBuiltIn(string? reference) =>
        reference?.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) == true;

    public static CardArt? Find(string? reference) =>
        IsBuiltIn(reference) ? All.FirstOrDefault(a => a.Key.Equals(reference![Prefix.Length..], StringComparison.OrdinalIgnoreCase)) : null;

    /// <summary>The art that goes with an icon, if any.</summary>
    public static CardArt? ForIcon(string? iconKey) =>
        iconKey == null ? null : All.FirstOrDefault(a => a.Key == iconKey);

    /// <summary>The picture a card actually shows for a choice and icon (null: none).</summary>
    /// <remarks>Built-in art only ever goes with its own icon: an older "builtin:key" choice counts as Automatic.</remarks>
    public static string? Resolve(string? cardImage, string? iconKey) => cardImage switch
    {
        null or "" => ForIcon(iconKey)?.Reference,
        Device.NoCardImage => null,
        _ when IsBuiltIn(cardImage) => ForIcon(iconKey)?.Reference,
        _ => cardImage,
    };

    public static string? Resolve(Device d) => Resolve(d.CardImage, d.Icon);

    /// <summary>The strength a picture shows at: the chosen one, else a default for its kind.</summary>
    public static double Opacity(string? picture, double? chosen) =>
        chosen is > 0 and <= 1 ? chosen.Value : IsBuiltIn(picture) ? DefaultArtOpacity : DefaultPictureOpacity;
}
