using System.IO;
using Microsoft.Win32;

namespace JetKVM.Desktop.Core;

/// <summary>jetkvm:// URL protocol registration (per-user) and desktop shortcuts.</summary>
public static class ShellIntegration
{
    private const string ProtocolKey = @"Software\Classes\jetkvm";

    /// <summary>Registers (or re-points) jetkvm:// at this executable. Per-user, no admin needed.</summary>
    public static void RegisterUrlProtocol()
    {
        try
        {
            var exe = AppPaths.ExecutablePath;
            var command = $"\"{exe}\" \"%1\"";
            using var existing = Registry.CurrentUser.OpenSubKey(ProtocolKey + @"\shell\open\command");
            if (existing?.GetValue(null) as string == command) return;

            using var key = Registry.CurrentUser.CreateSubKey(ProtocolKey);
            key.SetValue(null, "URL:JetKVM Protocol");
            key.SetValue("URL Protocol", "");
            using (var icon = key.CreateSubKey("DefaultIcon"))
                icon.SetValue(null, $"\"{exe}\",0");
            using (var cmd = key.CreateSubKey(@"shell\open\command"))
                cmd.SetValue(null, command);
            Log.Info($"Registered jetkvm:// protocol → {exe}");
        }
        catch (Exception ex)
        {
            Log.Error("Failed to register jetkvm:// protocol", ex);
        }
    }

    /// <summary>Creates a .lnk on the desktop that connects straight to the device.</summary>
    public static string CreateDesktopShortcut(Device device, bool fullscreen)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var safeName = string.Concat(device.DisplayName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var path = Path.Combine(desktop, $"JetKVM - {safeName}.lnk");

        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("Windows Script Host is not available.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = AppPaths.ExecutablePath;
            link.Arguments = $"--connect \"{device.DisplayName}\"" + (fullscreen ? " --fullscreen" : "");
            link.WorkingDirectory = Path.GetDirectoryName(AppPaths.ExecutablePath);
            link.IconLocation = AppPaths.ExecutablePath + ",0";
            link.Description = $"Connect to {device.DisplayName} ({device.Host})";
            link.Save();
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
        return path;
    }
}
