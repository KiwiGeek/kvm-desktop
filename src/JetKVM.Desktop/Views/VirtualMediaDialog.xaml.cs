using System.Windows;
using JetKVM.Desktop.Native;

namespace JetKVM.Desktop.Views;

public partial class VirtualMediaDialog : Wpf.Ui.Controls.FluentWindow
{
    private readonly NativeJetKvmSession _session;
    private readonly CancellationTokenSource _cts = new();
    private bool _busy;

    internal VirtualMediaDialog(NativeJetKvmSession session)
    {
        _session = session;
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
        Closed += (_, _) => _cts.Cancel();
    }

    private async Task RefreshAsync()
    {
        if (_busy) return;
        SetBusy(true, "Loading virtual media…");
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            var state = await _session.GetVirtualMediaStateAsync(_cts.Token);
            var files = await _session.ListStorageFilesAsync(_cts.Token);
            var space = await _session.GetStorageSpaceAsync(_cts.Token);
            MountText.Text = state?.Describe() ?? "Nothing is mounted.";
            SpaceText.Text = space.Describe();
            FileList.ItemsSource = files;
            ProgressText.Text = files.Count == 0 ? "No images are stored on the JetKVM yet." : "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void OnUploadClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Upload an image to the JetKVM",
            Filter = "Disk images|*.iso;*.img;*.ima;*.bin|All files|*.*",
        };
        if (dlg.ShowDialog(this) != true) return;
        await RunAsync($"Uploading {System.IO.Path.GetFileName(dlg.FileName)}…", async progress =>
        {
            UploadBar.Visibility = Visibility.Visible;
            UploadBar.IsIndeterminate = true;
            await _session.UploadStorageFileAsync(dlg.FileName, progress, _cts.Token);
        });
    }

    private async void OnMountCdClick(object sender, RoutedEventArgs e) =>
        await MountSelectedAsync(sender, VirtualMediaMode.CdRom);

    private async void OnMountDiskClick(object sender, RoutedEventArgs e) =>
        await MountSelectedAsync(sender, VirtualMediaMode.Disk);

    private async Task MountSelectedAsync(object sender, VirtualMediaMode mode)
    {
        if (sender is not FrameworkElement { Tag: string filename }) return;
        await RunAsync($"Mounting {filename}…", async _ =>
            await _session.MountStorageAsync(filename, mode, _cts.Token));
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string filename }) return;
        if (MessageBox.Show(this, $"Delete {filename} from the JetKVM?", "Virtual media",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        await RunAsync($"Deleting {filename}…", async _ =>
            await _session.DeleteStorageFileAsync(filename, _cts.Token));
    }

    private async void OnUnmountClick(object sender, RoutedEventArgs e) =>
        await RunAsync("Unmounting…", async _ => await _session.UnmountImageAsync(_cts.Token));

    private async void OnMountUrlClick(object sender, RoutedEventArgs e) =>
        await MountUrlAsync(VirtualMediaMode.CdRom);

    private async void OnMountUrlDiskClick(object sender, RoutedEventArgs e) =>
        await MountUrlAsync(VirtualMediaMode.Disk);

    private async Task MountUrlAsync(VirtualMediaMode mode)
    {
        var url = UrlBox.Text?.Trim() ?? "";
        if (url.Length == 0)
        {
            ShowError("Enter an HTTP or HTTPS image URL.");
            return;
        }
        await RunAsync("Mounting URL…", async _ => await _session.MountHttpAsync(url, mode, _cts.Token));
    }

    private async Task RunAsync(string status, Func<IProgress<string>, Task> work)
    {
        if (_busy) return;
        SetBusy(true, status);
        ErrorText.Visibility = Visibility.Collapsed;
        var progress = new Progress<string>(text => ProgressText.Text = text);
        try
        {
            await work(progress);
            _busy = false;
            await RefreshAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        FileList.IsEnabled = !busy;
        UrlBox.IsEnabled = !busy;
        if (status != null) ProgressText.Text = status;
        if (!busy)
        {
            UploadBar.Visibility = Visibility.Collapsed;
            UploadBar.IsIndeterminate = false;
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
