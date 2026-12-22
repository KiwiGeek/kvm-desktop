using System.IO;
using JetKVM.Desktop.Core;
using Microsoft.Web.WebView2.Core;

namespace JetKVM.Desktop.Web;

/// <summary>Shared WebView2 environment (one browser process group per app instance).</summary>
public static class WebViewHost
{
    private static Task<CoreWebView2Environment>? _environment;
    private static string? _bridgeScript;

    /// <summary>Set JETKVM_DEVTOOLS_PORT to expose the Chrome DevTools protocol for debugging.</summary>
    public static bool DevToolsEnabled => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("JETKVM_DEVTOOLS_PORT"));

    public static Task<CoreWebView2Environment> GetEnvironmentAsync() => _environment ??= CreateAsync();

    private static async Task<CoreWebView2Environment> CreateAsync()
    {
        var args = "--autoplay-policy=no-user-gesture-required --disable-features=msSmartScreenProtection,msWebOOUI,msPdfOOUI";
        var port = Environment.GetEnvironmentVariable("JETKVM_DEVTOOLS_PORT");
        if (int.TryParse(port, out var p) && p > 0)
            args += $" --remote-debugging-port={p}";

        var options = new CoreWebView2EnvironmentOptions(args)
        {
            AreBrowserExtensionsEnabled = false,
        };
        // Debug instances get their own profile so their browser arguments never clash with a normal instance.
        var dataDir = DevToolsEnabled ? AppPaths.WebViewDataDirectory + "-debug" : AppPaths.WebViewDataDirectory;
        Directory.CreateDirectory(dataDir);
        return await CoreWebView2Environment.CreateAsync(null, dataDir, options);
    }

    /// <summary>Returns the installed WebView2 runtime version, or null if it's missing.</summary>
    public static string? GetRuntimeVersion()
    {
        try { return CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException) { return null; }
    }

    public static string BridgeScript
    {
        get
        {
            if (_bridgeScript != null) return _bridgeScript;
            using var s = typeof(WebViewHost).Assembly.GetManifestResourceStream("JetKVM.Desktop.Web.bridge.js")
                ?? throw new InvalidOperationException("bridge.js resource missing");
            using var r = new StreamReader(s);
            return _bridgeScript = r.ReadToEnd();
        }
    }
}
