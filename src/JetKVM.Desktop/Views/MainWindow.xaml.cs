using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using JetKVM.Desktop.Core;
using Wpf.Ui.Controls;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace JetKVM.Desktop.Views;

public partial class MainWindow : FluentWindow
{
    private readonly ObservableCollection<DeviceItem> _items = [];
    private readonly DispatcherTimer _probeTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    private int _probeGeneration;

    public MainWindow()
    {
        InitializeComponent();
        DeviceList.ItemsSource = _items;
        Reload();
        DeviceStore.Default.Changed += OnStoreChanged;
        _probeTimer.Tick += (_, _) => _ = ProbeAllAsync(showChecking: false);
        _probeTimer.Start();
        AppSettings.Changed += OnSettingsChanged;
        Loaded += (_, _) => ApplyBackground();
        StateChanged += (_, _) =>
        {
            // No point animating a minimised window.
            if (WindowState == WindowState.Minimized) ArtBackground.Pause();
            else ArtBackground.Resume();
        };
        Closed += (_, _) =>
        {
            _probeTimer.Stop();
            ArtBackground.Stop();
            DeviceStore.Default.Changed -= OnStoreChanged;
            AppSettings.Changed -= OnSettingsChanged;
        };
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => ApplyBackground();

    private void ApplyBackground()
    {
        var s = AppSettings.Current;
        ArtBackground.Opacity = s.ClampedStrength;
        if (s.BackgroundArt) ArtBackground.Start();
        else ArtBackground.Stop();
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => new SettingsDialog { Owner = this }.ShowDialog();

    private void OnStoreChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(Reload);

    private void Reload()
    {
        var previous = _items.ToDictionary(i => i.Device.Id, i => i.Status);
        _items.Clear();
        foreach (var d in DeviceStore.Default.Load().OrderByDescending(d => d.LastConnected ?? DateTime.MinValue).ThenBy(d => d.DisplayName, StringComparer.CurrentCultureIgnoreCase))
            _items.Add(new DeviceItem(d) { Status = previous.GetValueOrDefault(d.Id, DeviceReachability.Checking) });

        CountText.Text = _items.Count switch
        {
            0 => "Add a JetKVM to get started",
            1 => "1 device",
            var n => $"{n} devices",
        };
        EmptyState.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _ = ProbeAllAsync(showChecking: false);
    }

    private async Task ProbeAllAsync(bool showChecking)
    {
        var generation = ++_probeGeneration;
        var items = _items.ToList();
        if (showChecking) foreach (var i in items) i.Status = DeviceReachability.Checking;
        await Task.WhenAll(items.Select(async item =>
        {
            DeviceStatus? status = null;
            try { status = await JetKvmApi.GetStatusAsync(item.Device.BaseUri); }
            catch (UriFormatException) { }
            if (generation == _probeGeneration || item.Status == DeviceReachability.Checking)
                item.Status = status != null ? DeviceReachability.Online : DeviceReachability.Offline;
        }));
    }

    private static DeviceItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as DeviceItem;

    private void OnAddClick(object sender, RoutedEventArgs e)
    {
        var dialog = DeviceDialog.ForAdd();
        dialog.Owner = this;
        dialog.ShowDialog();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = ProbeAllAsync(showChecking: true);

    private void OnConnectClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) SessionLauncher.Open(item.Device, item.Device.StartFullscreen);
    }

    private void OnConnectFullscreenClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) SessionLauncher.Open(item.Device, fullscreen: true);
    }

    private void OnCardMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && ItemOf(sender) is { } item)
        {
            SessionLauncher.Open(item.Device, item.Device.StartFullscreen);
            e.Handled = true;
        }
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { ContextMenu: { } menu } button)
        {
            menu.DataContext = button.DataContext;
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    private void OnEditClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        var dialog = DeviceDialog.ForEdit(item.Device);
        dialog.Owner = this;
        dialog.ShowDialog();
    }

    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        var answer = MessageBox.Show(this, $"Remove {item.Name} from your devices? Its saved password will be deleted.",
            "Remove device", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.OK) DeviceStore.Default.Remove(item.Device.Id);
    }

    private void OnShortcutClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        try
        {
            var path = ShellIntegration.CreateDesktopShortcut(item.Device, item.Device.StartFullscreen);
            MessageBox.Show(this, $"Created a shortcut on your desktop:\n{path}", "JetKVM", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Log.Error("Creating shortcut failed", ex);
            MessageBox.Show(this, $"Couldn't create the shortcut: {ex.Message}", "JetKVM", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnCopyCommandClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item)
            TrySetClipboard($"\"{AppPaths.ExecutablePath}\" --connect \"{item.Device.DisplayName}\"");
    }

    private void OnCopyLinkClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) TrySetClipboard(LaunchOptions.BuildUrl(item.Device.DisplayName));
    }

    private void OnOpenBrowserClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item)
            Process.Start(new ProcessStartInfo(item.Device.BaseUri.ToString()) { UseShellExecute = true });
    }

    private static void TrySetClipboard(string text)
    {
        for (var i = 0; i < 5; i++)
        {
            try { Clipboard.SetText(text); return; }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(50); }
        }
    }
}
