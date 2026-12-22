using System.IO;

namespace JetKVM.Desktop.Core;

/// <summary>Pictures chosen as device icons are copied into the app's data folder, so moving or
/// deleting the original doesn't break the icon.</summary>
public static class DeviceIconFiles
{
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".tif", ".tiff", ".webp"];

    public const string DialogFilter = "Pictures|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.ico;*.tif;*.tiff;*.webp|All files|*.*";

    /// <summary>Copies <paramref name="source"/> in and returns the copy's path.</summary>
    public static string Import(Guid deviceId, string source)
    {
        Directory.CreateDirectory(AppPaths.IconsDirectory);
        var ext = Path.GetExtension(source).ToLowerInvariant();
        if (!Extensions.Contains(ext)) ext = ".img";
        // A fresh name each time, so WPF never shows a cached older picture.
        var dest = Path.Combine(AppPaths.IconsDirectory, $"{deviceId:N}-{DateTime.UtcNow.Ticks:x}{ext}");
        File.Copy(source, dest, overwrite: true);
        return dest;
    }

    /// <summary>Deletes a copy made by <see cref="Import"/>; ignores anything outside the icons folder.</summary>
    public static void Delete(string? path)
    {
        if (!IsOwned(path)) return;
        try { File.Delete(path!); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Delete icon", ex); }
    }

    public static bool IsOwned(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var dir = Path.GetFullPath(AppPaths.IconsDirectory).TrimEnd('\\') + "\\";
        return Path.GetFullPath(path).StartsWith(dir, StringComparison.OrdinalIgnoreCase);
    }
}
