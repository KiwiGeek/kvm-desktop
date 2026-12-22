using System.Windows;
using JetKVM.Desktop.Core;
using Wpf.Ui.Controls;

namespace JetKVM.Desktop.Views;

public partial class DeviceDialog : FluentWindow
{
    private enum Mode { Add, Edit, QuickConnect }

    private readonly Mode _mode;
    private readonly Device _device;
    private bool _busy;
    private string? _lastFailedKey;

    /// <summary>The saved (or, for quick connect, possibly unsaved) device after OK.</summary>
    public Device? Result { get; private set; }

    private DeviceDialog(Mode mode, Device device)
    {
        InitializeComponent();
        _mode = mode;
        _device = device;

        HostBox.Text = device.Host;
        NameBox.Text = device.Name;
        AudioCheck.IsChecked = device.AudioEnabled;
        CaptureCheck.IsChecked = device.CaptureSystemKeys;
        FullscreenCheck.IsChecked = device.StartFullscreen;

        switch (mode)
        {
            case Mode.Edit:
                Title = TitleBar.Title = "Edit device";
                HeaderText.Text = $"Edit {device.DisplayName}";
                SubheaderText.Text = "Change the address, name or options for this JetKVM.";
                PasswordBox.PlaceholderText = device.ProtectedPassword != null
                    ? "Leave blank to keep the saved password"
                    : "Device password";
                break;
            case Mode.QuickConnect:
                Title = TitleBar.Title = "Connect";
                HeaderText.Text = $"Connect to {device.Host}";
                SubheaderText.Text = "This device isn't saved yet. Enter its password to connect.";
                SaveCheck.Visibility = Visibility.Visible;
                OptionsPanel.Visibility = Visibility.Collapsed;
                SaveButton.Content = "Connect";
                break;
        }

        Loaded += (_, _) =>
        {
            if (mode == Mode.QuickConnect || mode == Mode.Edit) PasswordBox.Focus();
            else HostBox.Focus();
        };
        HostBox.TextChanged += (_, _) => ResetFailure();
        PasswordBox.PasswordChanged += (_, _) => ResetFailure();
    }

    public static DeviceDialog ForAdd() => new(Mode.Add, new Device());

    public static DeviceDialog ForEdit(Device device) => new(Mode.Edit, device.Clone());

    public static DeviceDialog ForQuickConnect(string host) => new(Mode.QuickConnect, new Device { Host = host });

    private void ResetFailure()
    {
        if (_lastFailedKey == null) return;
        _lastFailedKey = null;
        SaveButton.Content = _mode == Mode.QuickConnect ? "Connect" : "Save";
    }

    private string? EffectivePassword()
    {
        var typed = PasswordBox.Password;
        if (!string.IsNullOrEmpty(typed)) return typed;
        return _mode == Mode.Edit ? _device.GetPassword() : null;
    }

    private bool TryReadHost(out string host)
    {
        if (Device.TryNormalizeHost(HostBox.Text, out host, out var error)) return true;
        ShowInfo(InfoBarSeverity.Error, "Check the address", error!);
        HostBox.Focus();
        return false;
    }

    private void ShowInfo(InfoBarSeverity severity, string title, string message)
    {
        Info.Severity = severity;
        Info.Title = title;
        Info.Message = message;
        Info.IsOpen = true;
    }

    private async Task<bool> TestAsync(string host, string? password)
    {
        _busy = true;
        TestButton.IsEnabled = SaveButton.IsEnabled = false;
        ShowInfo(InfoBarSeverity.Informational, "Testing…", $"Signing in to {host}");
        try
        {
            var baseUri = Device.BuildBaseUri(host);
            var status = await JetKvmApi.GetStatusAsync(baseUri);
            if (status == null)
            {
                ShowInfo(InfoBarSeverity.Error, "Can't reach the device",
                    $"Nothing answered at {baseUri.Authority}. Check the IP address and that this PC is on the same network.");
                return false;
            }
            if (!status.IsSetup)
            {
                ShowInfo(InfoBarSeverity.Warning, "Device not set up",
                    "This JetKVM hasn't been set up yet. You'll be taken through setup when you connect.");
                return true;
            }
            var login = await JetKvmApi.LoginAsync(baseUri, password);
            if (!login.Success)
            {
                ShowInfo(InfoBarSeverity.Error, "Sign-in failed", login.Error ?? "Unknown error");
                return false;
            }
            ShowInfo(InfoBarSeverity.Success, "Connected", $"Signed in to {baseUri.Authority}.");
            return true;
        }
        finally
        {
            _busy = false;
            TestButton.IsEnabled = SaveButton.IsEnabled = true;
        }
    }

    private async void OnTestClick(object sender, RoutedEventArgs e)
    {
        if (_busy || !TryReadHost(out var host)) return;
        await TestAsync(host, EffectivePassword());
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_busy || !TryReadHost(out var host)) return;
        var password = EffectivePassword();
        var key = host + "\n" + password;

        // Verify first; a second click after a failure saves anyway (e.g. device is offline right now).
        if (_lastFailedKey != key && !await TestAsync(host, password))
        {
            _lastFailedKey = key;
            SaveButton.Content = _mode == Mode.QuickConnect ? "Connect anyway" : "Save anyway";
            return;
        }

        _device.Host = host;
        _device.Name = NameBox.Text.Trim();
        if (!string.IsNullOrEmpty(PasswordBox.Password) || _mode != Mode.Edit)
            _device.SetPassword(PasswordBox.Password);
        if (_mode != Mode.QuickConnect)
        {
            _device.AudioEnabled = AudioCheck.IsChecked == true;
            _device.CaptureSystemKeys = CaptureCheck.IsChecked == true;
            _device.StartFullscreen = FullscreenCheck.IsChecked == true;
        }

        if (_mode != Mode.QuickConnect || SaveCheck.IsChecked == true)
            DeviceStore.Default.Upsert(_device);

        Result = _device;
        DialogResult = true;
    }
}
