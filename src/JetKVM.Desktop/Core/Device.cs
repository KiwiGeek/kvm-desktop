using System.Text.Json.Serialization;

namespace JetKVM.Desktop.Core;

/// <summary>A JetKVM saved by the user.</summary>
public sealed class Device
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = "";

    /// <summary>IP address or host name, optionally with scheme and/or port (e.g. https://10.0.0.5:8443).</summary>
    public string Host { get; set; } = "";

    /// <summary>The device's local password, DPAPI-encrypted for the current Windows user (base64).</summary>
    public string? ProtectedPassword { get; set; }

    /// <summary>Play the target computer's audio on this PC.</summary>
    public bool AudioEnabled { get; set; } = true;

    /// <summary>Send Windows/system shortcuts (Win, Alt+Tab, ...) to the target instead of this PC.</summary>
    public bool CaptureSystemKeys { get; set; } = true;

    /// <summary>Open the session in full screen.</summary>
    public bool StartFullscreen { get; set; }

    /// <summary>
    /// Display to use for full screen: a number ("2"), "primary", or a monitor name. Null means
    /// whichever display the window is on.
    /// </summary>
    public string? FullscreenDisplay { get; set; }

    /// <summary>Hide this PC's mouse pointer while it's over the remote picture.</summary>
    public bool HideLocalCursor { get; set; }

    /// <summary>Kind of machine, shown as the device's icon (see DeviceIcons). Null is the default KVM icon.</summary>
    public string? Icon { get; set; }

    /// <summary>Icon tile colour key (see DeviceIcons). Null is Automatic: a logo's own colour, else blue.</summary>
    public string? IconColor { get; set; }

    /// <summary>
    /// The picture shown faded behind the device's card: a copy in the app's data folder,
    /// "builtin:key" for bundled art, "none", or null for Automatic (bundled art matching the icon).
    /// </summary>
    public string? CardImage { get; set; }

    /// <summary>How strongly the card picture shows, 0.05–1; null for the default.</summary>
    public double? CardImageOpacity { get; set; }

    /// <summary>Stored in <see cref="CardImage"/> to show no picture, even if the icon has matching art.</summary>
    public const string NoCardImage = "none";

    public DateTime? LastConnected { get; set; }

    [JsonIgnore]
    public Uri BaseUri => BuildBaseUri(Host);

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Host : Name;

    public string? GetPassword() => Secrets.Unprotect(ProtectedPassword);

    public void SetPassword(string? password) =>
        ProtectedPassword = string.IsNullOrEmpty(password) ? null : Secrets.Protect(password);

    public Device Clone() => (Device)MemberwiseClone();

    /// <summary>Normalises user input ("10.0.0.5", "kvm.lan:8080", "https://kvm") into a base URI.</summary>
    public static Uri BuildBaseUri(string host)
    {
        var h = (host ?? "").Trim();
        if (!h.Contains("://", StringComparison.Ordinal)) h = "http://" + h;
        var uri = new Uri(h, UriKind.Absolute);
        return new UriBuilder(uri.Scheme, uri.Host, uri.IsDefaultPort ? -1 : uri.Port).Uri;
    }

    public static bool TryNormalizeHost(string input, out string normalized, out string? error)
    {
        normalized = "";
        error = null;
        var h = (input ?? "").Trim().TrimEnd('/');
        if (h.Length == 0 || h.EndsWith(':'))
        {
            error = "Enter the device's IP address or host name.";
            return false;
        }
        try
        {
            var uri = BuildBaseUri(h);
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            {
                error = "Only http:// and https:// addresses are supported.";
                return false;
            }
            normalized = h.Contains("://", StringComparison.Ordinal) ? uri.GetLeftPart(UriPartial.Authority) : uri.Authority;
            return true;
        }
        catch (UriFormatException)
        {
            error = "That doesn't look like a valid IP address or host name.";
            return false;
        }
    }
}
