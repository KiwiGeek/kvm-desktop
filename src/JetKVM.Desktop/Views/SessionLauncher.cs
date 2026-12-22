using System.Windows;
using JetKVM.Desktop.Core;

namespace JetKVM.Desktop.Views;

public static class SessionLauncher
{
    /// <summary>
    /// Connects to a saved device by name/IP, or asks for the password of an unknown one.
    /// Returns false if the user cancelled.
    /// </summary>
    public static bool Connect(string target, bool fullscreen, Window? owner)
    {
        var device = DeviceStore.Default.Find(target);
        if (device == null)
        {
            if (!Device.TryNormalizeHost(target, out var host, out _))
            {
                MessageBox.Show($"No saved device is called \"{target}\", and it isn't a valid IP address or host name.",
                    "JetKVM", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            var dialog = DeviceDialog.ForQuickConnect(host);
            if (owner != null) dialog.Owner = owner;
            if (dialog.ShowDialog() != true || dialog.Result == null) return false;
            device = dialog.Result;
        }
        Open(device, fullscreen || device.StartFullscreen);
        return true;
    }

    public static void Open(Device device, bool fullscreen)
    {
        // Re-use an open session to the same device instead of fighting over the single WebRTC slot.
        var existing = Application.Current.Windows.OfType<SessionWindow>().FirstOrDefault(w => w.Device.Id == device.Id);
        if (existing != null)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            if (fullscreen && !existing.IsFullscreen) existing.SetFullscreen(true);
            return;
        }
        var w = new SessionWindow(device, fullscreen);
        App.Track(w);
        w.Show();
    }
}
