using System.IO;

namespace JetKVM.Desktop.Core;

public static class AppPaths
{
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JetKVMDesktop");

    public static string DevicesFile => Path.Combine(DataDirectory, "devices.json");

    public static string WebViewDataDirectory => Path.Combine(DataDirectory, "WebView2");

    public static string LogFile => Path.Combine(DataDirectory, "jetkvm.log");

    public static string ExecutablePath => Environment.ProcessPath
        ?? Path.Combine(AppContext.BaseDirectory, "JetKVM.exe");
}
