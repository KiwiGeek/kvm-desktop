using System.Windows;
using System.Windows.Threading;
using JetKVM.Desktop.Core;
using JetKVM.Desktop.Views;
using JetKVM.Desktop.Web;
using Wpf.Ui.Appearance;

namespace JetKVM.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;
        Log.Info($"Starting JetKVM Desktop {typeof(App).Assembly.GetName().Version} args=[{string.Join(' ', e.Args)}]");

        ApplicationThemeManager.ApplySystemTheme();

        var options = LaunchOptions.Parse(e.Args);
        if (options.ShowHelp)
        {
            var text = options.Error == null ? LaunchOptions.UsageText : options.Error + "\n\n" + LaunchOptions.UsageText;
            MessageBox.Show(text, "JetKVM", MessageBoxButton.OK, options.Error == null ? MessageBoxImage.Information : MessageBoxImage.Warning);
            Shutdown(options.Error == null ? 0 : 2);
            return;
        }

        if (WebViewHost.GetRuntimeVersion() == null)
        {
            MessageBox.Show(
                "JetKVM needs the Microsoft Edge WebView2 Runtime, which isn't installed.\n\n" +
                "Install it from https://go.microsoft.com/fwlink/p/?LinkId=2124703 and try again.",
                "JetKVM", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        // Hand off to an already-running instance (debug instances with DevTools run separately).
        if (!WebViewHost.DevToolsEnabled)
        {
            _instance = SingleInstance.TryAcquire(e.Args);
            if (_instance == null)
            {
                Shutdown(0);
                return;
            }
            _instance.Listen(args => Dispatcher.BeginInvoke(() => HandleForwardedArgs(args)));
        }

        // Debug/test instances leave jetkvm:// pointing at the normal install.
        if (!WebViewHost.DevToolsEnabled && Environment.GetEnvironmentVariable("JETKVM_DATA_DIR") == null)
            ShellIntegration.RegisterUrlProtocol();

        if (options.Target != null && SessionLauncher.Connect(options.Target, options.Fullscreen, owner: null, options.Display))
            return;

        ShowMainWindow();
    }

    private SingleInstance? _instance;

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Arguments from a second launch (shortcut, jetkvm:// link, command line).</summary>
    private static void HandleForwardedArgs(string[] args)
    {
        Log.Info($"Arguments from another launch: [{string.Join(' ', args)}]");
        var options = LaunchOptions.Parse(args);
        if (options.ShowHelp)
        {
            MessageBox.Show(options.Error ?? LaunchOptions.UsageText, "JetKVM");
            return;
        }
        var owner = Current.Windows.OfType<Views.MainWindow>().FirstOrDefault();
        if (options.Target == null || !SessionLauncher.Connect(options.Target, options.Fullscreen, owner, options.Display))
            ShowMainWindow();
    }

    public static void ShowMainWindow()
    {
        var existing = Current.Windows.OfType<Views.MainWindow>().FirstOrDefault();
        if (existing != null)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        var w = new Views.MainWindow();
        Track(w);
        w.Show();
    }

    /// <summary>Shut down once the last main/session window closes (dialogs don't count).</summary>
    public static void Track(Window window)
    {
        window.Closed += (_, _) =>
        {
            var anyLeft = Current.Windows.Cast<Window>().Any(w => w != window && w is Views.MainWindow or SessionWindow or NativeSessionWindow);
            if (!anyLeft) Current.Shutdown();
        };
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled exception", e.Exception);
        MessageBox.Show($"Something went wrong:\n\n{e.Exception.Message}\n\nDetails were written to {AppPaths.LogFile}",
            "JetKVM", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
