using JetKVM.Desktop.Core;

namespace JetKVM.Desktop.Views;

/// <summary>
/// Card pictures bundled with the app (Assets/CardArt). They aren't chosen directly: with the card
/// picture on Automatic, a device whose icon matches <see cref="IconKey"/> shows the art.
/// </summary>
public sealed record CardArt(string Key, string Label, string IconKey)
{
    public const string Prefix = "builtin:";

    /// <summary>Art is drawn for card backgrounds (dark behind the text), so it can show strongly.</summary>
    public const double DefaultArtOpacity = 0.6;

    /// <summary>People's own pictures can be anything, so they start faint.</summary>
    public const double DefaultPictureOpacity = 0.3;

    public static readonly IReadOnlyList<CardArt> All =
    [
        new("macos", "macOS", "apple"),
        new("omarchy", "Omarchy", "omarchy"),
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
        iconKey == null ? null : All.FirstOrDefault(a => a.IconKey == iconKey);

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
