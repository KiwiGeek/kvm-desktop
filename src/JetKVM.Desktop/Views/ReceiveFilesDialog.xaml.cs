using System.IO;
using System.Windows;
using System.Windows.Input;
using JetKVM.Desktop.Native;

namespace JetKVM.Desktop.Views;

public partial class ReceiveFilesDialog : Wpf.Ui.Controls.FluentWindow
{
    private readonly NativeJetKvmSession _session;
    private readonly CancellationTokenSource _cts = new();
    private GuestFilePuller? _puller;
    private bool _busy;

    internal ReceiveFilesDialog(NativeJetKvmSession session)
    {
        _session = session;
        InitializeComponent();
        Loaded += async (_, _) => await StartAsync();
        Closed += (_, _) =>
        {
            _cts.Cancel();
            _puller?.Dispose();
            _puller = null;
        };
    }

    private async Task StartAsync()
    {
        SetBusy(true, "Opening a private terminal on the target…");
        try
        {
            _puller = new GuestFilePuller(_session);
            await _puller.StartAsync(_cts.Token);
            PathBox.Text = _puller.Shell.StartPath;
            await ListAsync(PathBox.Text);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            SetBusy(false);
        }
    }

    private async Task ListAsync(string path)
    {
        if (_puller == null) return;
        SetBusy(true, "Listing the target folder…");
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            var entries = await _puller.ListAsync(path, _cts.Token);
            PathBox.Text = path;
            FileList.ItemsSource = entries;
            ProgressText.Text = entries.Count == 0 ? "This folder is empty." : $"{entries.Count} items.";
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

    private async void OnOpenClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        await ListAsync(PathBox.Text.Trim());
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        await ListAsync(PathBox.Text.Trim());
    }

    private async void OnUpClick(object sender, RoutedEventArgs e)
    {
        if (_puller == null || _busy) return;
        await ListAsync(GuestFilePull.Parent(_puller.Shell.Kind, PathBox.Text.Trim()));
    }

    private async void OnPathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await ListAsync(PathBox.Text.Trim());
    }

    private async void OnFileDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_puller == null || FileList.SelectedItem is not GuestFileEntry entry) return;
        var path = GuestFilePull.Join(_puller.Shell.Kind, PathBox.Text.Trim(), entry.Name);
        if (entry.IsDirectory) await ListAsync(path);
        else await ReceiveAsync([entry]);
    }

    private async void OnReceiveClick(object sender, RoutedEventArgs e)
    {
        var selected = FileList.SelectedItems.Cast<GuestFileEntry>().Where(entry => !entry.IsDirectory).ToList();
        if (selected.Count == 0)
        {
            ShowError("Select one or more files. Open a folder to go into it.");
            return;
        }
        await ReceiveAsync(selected);
    }

    private async Task ReceiveAsync(IReadOnlyList<GuestFileEntry> files)
    {
        if (_puller == null || _busy) return;
        string? singlePath = null;
        string? folder = null;
        if (files.Count == 1)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save file from the target",
                FileName = GuestFilePull.SafeLocalName(files[0].Name),
            };
            if (dlg.ShowDialog(this) != true) return;
            singlePath = dlg.FileName;
        }
        else
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Save files from the target" };
            if (dlg.ShowDialog(this) != true) return;
            folder = dlg.FolderName;
        }

        SetBusy(true, "Receiving files…");
        ErrorText.Visibility = Visibility.Collapsed;
        var progress = new Progress<string>(text => ProgressText.Text = text);
        try
        {
            foreach (var file in files)
            {
                var remote = GuestFilePull.Join(_puller.Shell.Kind, PathBox.Text.Trim(), file.Name);
                var local = singlePath ?? GuestFilePull.UniqueLocalPath(folder!, file.Name);
                await _puller.ReceiveAsync(remote, local, progress, _cts.Token);
            }
            ProgressText.Text = files.Count == 1
                ? $"Saved {files[0].Name} on this PC."
                : $"Saved {files.Count} files on this PC.";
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

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        FileList.IsEnabled = !busy;
        PathBox.IsEnabled = !busy;
        if (status != null) ProgressText.Text = status;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
