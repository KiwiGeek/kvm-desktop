namespace JetKVM.Desktop.Views;

/// <summary>Card pictures bundled with the app (Assets/CardArt). A device refers to one as "builtin:key".</summary>
public sealed record CardArt(string Key, string Label)
{
    public const string Prefix = "builtin:";

    public static readonly IReadOnlyList<CardArt> All =
    [
        new("macos", "macOS"),
        new("omarchy", "Omarchy"),
    ];

    /// <summary>The value stored in Device.CardImage.</summary>
    public string Reference => Prefix + Key;

    public Uri Uri => new($"pack://application:,,,/Assets/CardArt/{Key}.jpg", UriKind.Absolute);

    public static bool IsBuiltIn(string? reference) =>
        reference?.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) == true;

    public static CardArt? Find(string? reference) =>
        IsBuiltIn(reference) ? All.FirstOrDefault(a => a.Key.Equals(reference![Prefix.Length..], StringComparison.OrdinalIgnoreCase)) : null;
}
