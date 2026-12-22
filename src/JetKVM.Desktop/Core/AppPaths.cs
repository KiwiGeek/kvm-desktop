using System.IO;

namespace JetKVM.Desktop.Core;

public static class AppPaths
{
    /// <summary>%LOCALAPPDATA%\JetKVMDesktop, or JETKVM_DATA_DIR if set (for testing with a separate device list).</summary>
    public static string DataDirectory { get; } =
        Environment.GetEnvironmentVariable("JETKVM_DATA_DIR") is { Length: > 0 } custom
            ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JetKVMDesktop");

    public static string DevicesFile => Path.Combine(DataDirectory, "devices.json");

    public static string WebViewDataDirectory => Path.Combine(DataDirectory, "WebView2");

    /// <summary>Copies of pictures chosen for device cards.</summary>
    public static string PicturesDirectory => Path.Combine(DataDirectory, "pictures");

    public static string LogFile => Path.Combine(DataDirectory, "jetkvm.log");

    public static string ExecutablePath => Environment.ProcessPath
        ?? Path.Combine(AppContext.BaseDirectory, "JetKVM.exe");
}
