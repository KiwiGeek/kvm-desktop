using System.IO;

namespace JetKVM.Desktop.Core;

/// <summary>Pictures chosen for device cards are copied into the app's data folder, so moving or
/// deleting the original doesn't break the card.</summary>
public static class CardPictures
{
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".tif", ".tiff", ".webp"];

    public const string DialogFilter = "Pictures|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.ico;*.tif;*.tiff;*.webp|All files|*.*";

    /// <summary>Copies <paramref name="source"/> in and returns the copy's path.</summary>
    public static string Import(Guid deviceId, string source)
    {
        Directory.CreateDirectory(AppPaths.PicturesDirectory);
        var ext = Path.GetExtension(source).ToLowerInvariant();
        if (!Extensions.Contains(ext)) ext = ".img";
        // A fresh name each time, so WPF never shows a cached older picture.
        var dest = Path.Combine(AppPaths.PicturesDirectory, $"{deviceId:N}-{DateTime.UtcNow.Ticks:x}{ext}");
        File.Copy(source, dest, overwrite: true);
        return dest;
    }

    /// <summary>Deletes a copy made by <see cref="Import"/>; ignores anything outside the pictures folder.</summary>
    public static void Delete(string? path)
    {
        if (!IsOwned(path)) return;
        try { File.Delete(path!); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Delete card picture", ex); }
    }

    public static bool IsOwned(string? path)
    {
        // "builtin:..." pictures ship with the app and are never deleted.
        if (string.IsNullOrEmpty(path) || path.StartsWith("builtin:", StringComparison.OrdinalIgnoreCase)) return false;
        var dir = Path.GetFullPath(AppPaths.PicturesDirectory).TrimEnd('\\') + "\\";
        return Path.GetFullPath(path).StartsWith(dir, StringComparison.OrdinalIgnoreCase);
    }
}
