using System.Windows;
using System.Windows.Controls;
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
    private string? _iconImage;
    private readonly List<string> _imported = [];

    private sealed record DisplayChoice(string? Spec, string Label);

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
        HideCursorCheck.IsChecked = device.HideLocalCursor;
        InitIconChoices();
        InitDisplayChoices();
        Closed += (_, _) =>
        {
            // Pictures picked but not kept.
            foreach (var path in _imported.Where(p => p != Result?.IconImage)) DeviceIconFiles.Delete(path);
        };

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
            _device.HideLocalCursor = HideCursorCheck.IsChecked == true;
            _device.FullscreenDisplay = (DisplayCombo.SelectedItem as DisplayChoice)?.Spec;
            _device.Icon = SelectedIconKey();
            _device.IconColor = SelectedColorKey();
            if (_device.IconImage != _iconImage)
            {
                DeviceIconFiles.Delete(_device.IconImage);
                _device.IconImage = _iconImage;
            }
        }

        if (_mode != Mode.QuickConnect || SaveCheck.IsChecked == true)
            DeviceStore.Default.Upsert(_device);

        Result = _device;
        DialogResult = true;
    }

    // ------------------------------------------------------------------ icon

    private void InitIconChoices()
    {
        _iconImage = _device.IconImage;
        IconCombo.ItemsSource = DeviceIcons.Kinds;
        IconCombo.SelectedItem = DeviceIcons.KindOf(_device.Icon);
        var selected = DeviceIcons.ColorOf(_device.IconColor);
        foreach (var color in DeviceIcons.Colors)
        {
            var swatch = new RadioButton
            {
                Style = (Style)FindResource("SwatchStyle"),
                Background = color.Brush,
                Tag = color.Key,
                ToolTip = color.Label,
                GroupName = "IconColor",
                IsChecked = color == selected,
            };
            swatch.Checked += (_, _) => UpdateIconPreview();
            SwatchPanel.Children.Add(swatch);
        }
        UpdateIconPreview();
    }

    private string? SelectedIconKey() =>
        IconCombo.SelectedItem is DeviceIconKind k && k != DeviceIcons.Kinds[0] ? k.Key : null;

    private string? SelectedColorKey()
    {
        var key = SwatchPanel.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string;
        return key == DeviceIcons.Colors[0].Key ? null : key;
    }

    private void UpdateIconPreview()
    {
        IconPreview.Show(SelectedIconKey(), SelectedColorKey(), _iconImage);
        var hasPicture = _iconImage != null;
        ClearPictureButton.Visibility = hasPicture ? Visibility.Visible : Visibility.Collapsed;
        IconCombo.IsEnabled = SwatchPanel.IsEnabled = !hasPicture;
        SwatchPanel.Opacity = hasPicture ? 0.4 : 1;
    }

    private void OnIconChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SwatchPanel != null) UpdateIconPreview();
    }

    private void OnPictureClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a picture for this device", Filter = DeviceIconFiles.DialogFilter };
        if (dlg.ShowDialog(this) != true) return;
        if (DeviceIcons.LoadImage(dlg.FileName) == null)
        {
            ShowInfo(InfoBarSeverity.Error, "Can't use that file", "It couldn't be opened as a picture.");
            return;
        }
        try
        {
            var copy = DeviceIconFiles.Import(_device.Id, dlg.FileName);
            _imported.Add(copy);
            _iconImage = copy;
            UpdateIconPreview();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            ShowInfo(InfoBarSeverity.Error, "Can't use that file", ex.Message);
        }
    }

    private void OnClearPictureClick(object sender, RoutedEventArgs e)
    {
        _iconImage = null;
        UpdateIconPreview();
    }

    // ------------------------------------------------------------------ full-screen display

    private void InitDisplayChoices()
    {
        var displays = Displays.GetAll();
        var choices = new List<DisplayChoice>
        {
            new(null, "The display the window is on"),
            new(Displays.Primary, "Primary display"),
        };
        choices.AddRange(displays.Select(d => new DisplayChoice(d.Number.ToString(), d.Label)));

        var saved = _device.FullscreenDisplay;
        var match = choices.FirstOrDefault(c => string.Equals(c.Spec, saved, StringComparison.OrdinalIgnoreCase));
        if (match == null && saved != null)
        {
            // A monitor name typed on the command line, or a display that isn't connected now: keep it.
            var now = Displays.Find(saved, displays);
            match = new DisplayChoice(saved, now != null
                ? $"{Displays.Describe(saved)} — now {now.Label}"
                : $"{Displays.Describe(saved)} — not connected");
            choices.Add(match);
        }
        DisplayCombo.ItemsSource = choices;
        DisplayCombo.SelectedItem = match ?? choices[0];
    }

    private void OnIdentifyClick(object sender, RoutedEventArgs e) => IdentifyDisplays.Show();
}