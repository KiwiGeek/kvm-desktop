using System.IO;
using System.Text.Json;

namespace JetKVM.Desktop.Core;

/// <summary>App-wide preferences, saved in settings.json next to the device list.</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static AppSettings? _current;

    /// <summary>Slow pan-and-zoom slideshow of the card art behind the device list.</summary>
    public bool BackgroundArt { get; set; } = true;

    /// <summary>How strongly the background art shows, 0.05–0.6.</summary>
    public double BackgroundArtStrength { get; set; } = DefaultBackgroundArtStrength;

    /// <summary>OS Services terminal display: color, amber, or green.</summary>
    public string TerminalPhosphor { get; set; } = "color";

    public const double DefaultBackgroundArtStrength = 0.22;

    public static string FilePath => Path.Combine(AppPaths.DataDirectory, "settings.json");

    public static AppSettings Current => _current ??= Load();

    /// <summary>Raised on the calling thread after <see cref="Update"/>.</summary>
    public static event EventHandler? Changed;

    public static void Update(Action<AppSettings> change)
    {
        change(Current);
        Save(Current);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public double ClampedStrength => BackgroundArtStrength is >= 0.05 and <= 0.6 ? BackgroundArtStrength : DefaultBackgroundArtStrength;

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Error("Couldn't read settings; using defaults", ex);
        }
        return new AppSettings();
    }

    private static void Save(AppSettings s)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(s, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Couldn't save settings", ex);
        }
    }
}
