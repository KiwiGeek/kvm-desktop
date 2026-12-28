using System.Windows;
using JetKVM.Desktop.Native;

namespace JetKVM.Desktop.Views;

public partial class PowerDialog : Wpf.Ui.Controls.FluentWindow
{
    private readonly NativeJetKvmSession _session;
    private readonly CancellationTokenSource _cts = new();
    private bool _busy;
    private string _activeExtension = "";
    private IReadOnlyList<WakeOnLanDevice> _wakeDevices = [];

    internal PowerDialog(NativeJetKvmSession session)
    {
        _session = session;
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
        Closed += (_, _) => _cts.Cancel();
    }

    private async Task RefreshAsync()
    {
        if (_busy) return;
        SetBusy(true, "Reading power state…");
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            _activeExtension = await _session.GetActiveExtensionAsync(_cts.Token);
            ExtensionText.Text = "Accessory port: " + AccessoryExtension.Describe(_activeExtension);
            _wakeDevices = await _session.GetWakeOnLanDevicesAsync(_cts.Token);
            WakeList.ItemsSource = _wakeDevices;
            await RefreshAtxAsync();
            await RefreshDcAsync();
            ProgressText.Text = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            ProgressText.Text = "";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task RefreshAtxAsync()
    {
        var missing = AccessoryExtension.MissingMessage(AccessoryExtension.Atx, _activeExtension);
        if (!string.IsNullOrEmpty(missing))
        {
            AtxStatusText.Text = missing;
            return;
        }
        try
        {
            var state = await _session.GetAtxStateAsync(_cts.Token);
            AtxStatusText.Text = state.Describe();
        }
        catch (Exception ex)
        {
            AtxStatusText.Text = "ATX Power Control is on, but the board state could not be read. " + ex.Message;
        }
    }

    private async Task RefreshDcAsync()
    {
        var missing = AccessoryExtension.MissingMessage(AccessoryExtension.Dc, _activeExtension);
        if (!string.IsNullOrEmpty(missing))
        {
            DcStatusText.Text = missing;
            return;
        }
        try
        {
            var state = await _session.GetDcPowerStateAsync(_cts.Token);
            DcStatusText.Text = state.Describe();
        }
        catch (Exception ex)
        {
            DcStatusText.Text = "DC Power Control is on, but the board state could not be read. " + ex.Message;
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void OnWakeClick(object sender, RoutedEventArgs e)
    {
        await RunAsync("Waking the computer…", async () =>
        {
            await _session.WakeHostAsync(_cts.Token);
            ProgressText.Text = "Wake signal sent.";
        });
    }

    private async void OnSendSavedWolClick(object sender, RoutedEventArgs e)
    {
        if (WakeList.SelectedItem is not WakeOnLanDevice device)
        {
            ShowError("Select a saved Wake-on-LAN device.");
            return;
        }
        await SendWolAsync(device.MacAddress, device.BroadcastIp);
    }

    private async void OnSendTypedWolClick(object sender, RoutedEventArgs e)
    {
        if (!TryReadWolFields(out var mac, out var broadcast, out var error))
        {
            ShowError(error);
            return;
        }
        await SendWolAsync(mac, broadcast);
    }

    private async Task SendWolAsync(string mac, string? broadcast)
    {
        await RunAsync("Sending Wake-on-LAN…", async () =>
        {
            await _session.SendWakeOnLanAsync(mac, string.IsNullOrWhiteSpace(broadcast) ? null : broadcast, _cts.Token);
            ProgressText.Text = "Wake-on-LAN packet sent.";
        });
    }

    private async void OnSaveWolClick(object sender, RoutedEventArgs e)
    {
        if (!TryReadWolFields(out var mac, out var broadcast, out var error))
        {
            ShowError(error);
            return;
        }
        var name = WolNameBox.Text.Trim();
        if (name.Length == 0) name = mac;
        await RunAsync("Saving the Wake-on-LAN device…", async () =>
        {
            var next = _wakeDevices
                .Where(device => !string.Equals(device.MacAddress, mac, StringComparison.OrdinalIgnoreCase))
                .Append(new WakeOnLanDevice { Name = name, MacAddress = mac, BroadcastIp = broadcast })
                .ToList();
            await _session.SaveWakeOnLanDevicesAsync(next, _cts.Token);
            _wakeDevices = await _session.GetWakeOnLanDevicesAsync(_cts.Token);
            WakeList.ItemsSource = _wakeDevices;
            ProgressText.Text = "Wake-on-LAN device saved.";
        });
    }

    private async void OnRemoveWolClick(object sender, RoutedEventArgs e)
    {
        if (WakeList.SelectedItem is not WakeOnLanDevice device)
        {
            ShowError("Select a saved Wake-on-LAN device to remove.");
            return;
        }
        await RunAsync("Removing the Wake-on-LAN device…", async () =>
        {
            var next = _wakeDevices.Where(item => !ReferenceEquals(item, device)).ToList();
            await _session.SaveWakeOnLanDevicesAsync(next, _cts.Token);
            _wakeDevices = await _session.GetWakeOnLanDevicesAsync(_cts.Token);
            WakeList.ItemsSource = _wakeDevices;
            ProgressText.Text = "Wake-on-LAN device removed.";
        });
    }

    private async void OnAtxPowerClick(object sender, RoutedEventArgs e) =>
        await RunAtxAsync("power-short", "Press the power button on the target?");

    private async void OnAtxLongClick(object sender, RoutedEventArgs e) =>
        await RunAtxAsync("power-long", "Hold the power button for five seconds? This can force the target off.");

    private async void OnAtxResetClick(object sender, RoutedEventArgs e) =>
        await RunAtxAsync("reset", "Press reset on the target?");

    private async Task RunAtxAsync(string action, string confirm)
    {
        var missing = AccessoryExtension.MissingMessage(AccessoryExtension.Atx, _activeExtension);
        if (!string.IsNullOrEmpty(missing))
        {
            ShowError(missing);
            return;
        }
        if (MessageBox.Show(this, confirm, "ATX power", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
            return;
        await RunAsync("Sending the ATX action…", async () =>
        {
            await _session.SetAtxPowerActionAsync(action, _cts.Token);
            await RefreshAtxAsync();
            ProgressText.Text = "ATX action sent.";
        });
    }

    private async void OnDcOnClick(object sender, RoutedEventArgs e) => await RunDcAsync(true);
    private async void OnDcOffClick(object sender, RoutedEventArgs e) => await RunDcAsync(false);

    private async Task RunDcAsync(bool enabled)
    {
        var missing = AccessoryExtension.MissingMessage(AccessoryExtension.Dc, _activeExtension);
        if (!string.IsNullOrEmpty(missing))
        {
            ShowError(missing);
            return;
        }
        if (!enabled
            && MessageBox.Show(this, "Turn DC power off? The target will lose power.", "DC power",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
            return;
        await RunAsync(enabled ? "Turning DC power on…" : "Turning DC power off…", async () =>
        {
            await _session.SetDcPowerStateAsync(enabled, _cts.Token);
            await RefreshDcAsync();
            ProgressText.Text = enabled ? "DC power is on." : "DC power is off.";
        });
    }

    private async void OnActivateAtxClick(object sender, RoutedEventArgs e) =>
        await ActivateAsync(AccessoryExtension.Atx);

    private async void OnActivateDcClick(object sender, RoutedEventArgs e) =>
        await ActivateAsync(AccessoryExtension.Dc);

    private async Task ActivateAsync(string extensionId)
    {
        if (string.Equals(_activeExtension, extensionId, StringComparison.Ordinal))
        {
            ProgressText.Text = AccessoryExtension.Describe(extensionId) + " is already on.";
            return;
        }
        var prompt = string.IsNullOrEmpty(_activeExtension)
            ? $"Turn on {AccessoryExtension.Describe(extensionId)}?"
            : $"Turn on {AccessoryExtension.Describe(extensionId)}? This turns off {AccessoryExtension.Describe(_activeExtension)}.";
        if (MessageBox.Show(this, prompt, "Accessory port", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        await RunAsync("Turning on the accessory…", async () =>
        {
            await _session.SetActiveExtensionAsync(extensionId, _cts.Token);
            _activeExtension = await _session.GetActiveExtensionAsync(_cts.Token);
            ExtensionText.Text = "Accessory port: " + AccessoryExtension.Describe(_activeExtension);
            await RefreshAtxAsync();
            await RefreshDcAsync();
            ProgressText.Text = AccessoryExtension.Describe(_activeExtension) + " is on.";
        });
    }

    private bool TryReadWolFields(out string mac, out string broadcast, out string error)
    {
        mac = "";
        broadcast = "";
        error = "";
        if (!PowerControl.TryNormalizeMac(WolMacBox.Text, out mac))
        {
            error = "Enter a MAC address such as aa:bb:cc:dd:ee:ff.";
            return false;
        }
        if (!PowerControl.TryNormalizeBroadcast(WolBroadcastBox.Text, out broadcast))
        {
            error = "Enter a valid IPv4 broadcast address, or leave it blank.";
            return false;
        }
        return true;
    }

    private async Task RunAsync(string status, Func<Task> work)
    {
        if (_busy) return;
        SetBusy(true, status);
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            await work();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            ProgressText.Text = "";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        if (status != null) ProgressText.Text = status;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
