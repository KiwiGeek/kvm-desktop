using System.Windows;
using JetKVM.Desktop.Native;
using Wpf.Ui.Controls;

namespace JetKVM.Desktop.Views;

public partial class OsServicesDialog : FluentWindow
{
    private readonly NativeJetKvmSession _session;
    private bool _loading = true;
    private bool _saving;

    internal OsServicesDialog(NativeJetKvmSession session)
    {
        _session = session;
        InitializeComponent();
        Loaded += async (_, _) => await LoadAsync();
        Closed += (_, _) => _session.OsServicesChanged -= OnSessionChanged;
        _session.OsServicesChanged += OnSessionChanged;
    }

    private void OnSessionChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (_saving || _loading) return;
        Apply(_session.OsServicesSettings, _session.OsServices);
    });

    private async Task LoadAsync()
    {
        _loading = true;
        SetBusy(true);
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            var settings = await _session.GetOsServicesSettingsAsync();
            Apply(settings, _session.OsServices);
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            SetBusy(false);
        }
        finally
        {
            _loading = false;
        }
    }

    private void Apply(OsServicesSettings? settings, OsServicesStatus? status)
    {
        if (settings == null) return;
        _loading = true;
        EnabledToggle.IsChecked = settings.Enabled;
        ClipboardToggle.IsChecked = settings.ClipboardEnabled;
        FilesToggle.IsChecked = settings.FilesEnabled;
        VideoToggle.IsChecked = settings.VideoEnabled;
        TerminalToggle.IsChecked = settings.TerminalEnabled;
        FeaturesCard.IsEnabled = settings.Enabled && !_saving;
        StatusText.Text = status?.Describe()
            ?? "These switches live on the JetKVM. The target still needs the OS Services app installed and running.";
        _loading = false;
        SetBusy(_saving);
    }

    private async void OnSettingToggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _saving) return;
        if (sender is not ToggleSwitch toggle) return;
        var field = FieldFor(toggle);
        if (field == null) return;
        var value = toggle.IsChecked == true;
        _saving = true;
        SetBusy(true);
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            var settings = await _session.SetOsServicesSettingAsync(field, value);
            Apply(settings, _session.OsServices);
            if (field == "enabled")
                StatusText.Text = value
                    ? "OS Services is on. The JetKVM is reconnecting USB to the target."
                    : "OS Services is off.";
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            Apply(_session.OsServicesSettings, _session.OsServices);
        }
        finally
        {
            _saving = false;
            SetBusy(false);
            FeaturesCard.IsEnabled = EnabledToggle.IsChecked == true;
        }
    }

    private string? FieldFor(ToggleSwitch toggle)
    {
        if (toggle == EnabledToggle) return "enabled";
        if (toggle == ClipboardToggle) return "clipboard_enabled";
        if (toggle == FilesToggle) return "files_enabled";
        if (toggle == VideoToggle) return "video_enabled";
        if (toggle == TerminalToggle) return "terminal_enabled";
        return null;
    }

    private void SetBusy(bool busy)
    {
        EnabledToggle.IsEnabled = !busy;
        FeaturesCard.IsEnabled = !busy && EnabledToggle.IsChecked == true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
