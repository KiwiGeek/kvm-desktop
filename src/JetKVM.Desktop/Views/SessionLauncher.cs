using System.Windows;
using JetKVM.Desktop.Core;

namespace JetKVM.Desktop.Views;

public static class SessionLauncher
{
    /// <summary>
    /// Connects to a saved device by name/IP, or asks for the password of an unknown one.
    /// Returns false if the user cancelled.
    /// </summary>
    /// <param name="display">Display for full screen, overriding the device's saved choice (null: use the saved one).</param>
    public static bool Connect(string target, bool fullscreen, Window? owner, string? display = null)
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
        Open(device, fullscreen || device.StartFullscreen, display);
        return true;
    }

    public static void Open(Device device, bool fullscreen, string? display = null)
    {
        // Re-use an open session to the same device instead of fighting over the single WebRTC slot.
        var existingNative = Application.Current.Windows.OfType<NativeSessionWindow>().FirstOrDefault(w => w.Device.Id == device.Id);
        if (existingNative != null)
        {
            if (display != null) existingNative.UseDisplay(display, moveNow: true);
            if (existingNative.WindowState == WindowState.Minimized) existingNative.WindowState = WindowState.Normal;
            existingNative.Activate();
            return;
        }
        var native = new NativeSessionWindow(device, fullscreen, display);
        App.Track(native);
        native.Show();
    }
}
