using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using JetKVM.Desktop.Core;
using JetKVM.Desktop.Input;

namespace JetKVM.Desktop.Views;

/// <summary>Moves windows between displays, in physical pixels (safe with per-monitor DPI).</summary>
internal static class DisplayPlacement
{
    /// <summary>The display a window is (mostly) on.</summary>
    public static PixelRect? MonitorBounds(nint hwnd)
    {
        var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST), ref mi))
            return null;
        var r = mi.rcMonitor;
        return new PixelRect(r.Left, r.Top, r.Right, r.Bottom);
    }

    public static bool IsOn(nint hwnd, DisplayInfo display) => MonitorBounds(hwnd) == display.Bounds;

    /// <summary>Centres a (normal-state) window in the display's work area, shrinking it if it doesn't fit.</summary>
    public static void CenterOn(nint hwnd, DisplayInfo display)
    {
        if (!NativeMethods.GetWindowRect(hwnd, out var wr)) return;
        var work = display.WorkArea;
        var w = Math.Min(wr.Right - wr.Left, work.Width);
        var h = Math.Min(wr.Bottom - wr.Top, work.Height);
        // Move first so a DPI change between displays is applied, then set the final rectangle.
        var x = work.Left + (work.Width - w) / 2;
        var y = work.Top + (work.Height - h) / 2;
        NativeMethods.SetWindowPos(hwnd, 0, x, y, 0, 0, NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        if (NativeMethods.GetWindowRect(hwnd, out wr))
        {
            w = Math.Min(wr.Right - wr.Left, work.Width);
            h = Math.Min(wr.Bottom - wr.Top, work.Height);
            x = work.Left + (work.Width - w) / 2;
            y = work.Top + (work.Height - h) / 2;
        }
        NativeMethods.SetWindowPos(hwnd, 0, x, y, w, h, NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>Puts a window back where it was (a rectangle from GetWindowRect).</summary>
    public static void Restore(nint hwnd, NativeMethods.RECT r)
    {
        NativeMethods.SetWindowPos(hwnd, 0, r.Left, r.Top, 0, 0, NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        NativeMethods.SetWindowPos(hwnd, 0, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }
}

/// <summary>Briefly shows each display's number (the one --display takes) in the middle of it.</summary>
internal static class IdentifyDisplays
{
    public static void Show()
    {
        foreach (var d in Displays.GetAll())
        {
            var label = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(new TextBlock
            {
                Text = d.Number.ToString(),
                FontSize = 110,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            label.Children.Add(new TextBlock
            {
                Text = (d.FriendlyName.Length > 0 ? d.FriendlyName : d.DeviceName) + (d.IsPrimary ? " · primary" : ""),
                FontSize = 14,
                Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(12, 0, 12, 16),
            });
            var w = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                Width = 240,
                Height = 220,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Content = new Border
                {
                    CornerRadius = new CornerRadius(16),
                    Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x1E, 0x5A, 0xDC)),
                    Child = label,
                },
            };
            w.SourceInitialized += (_, _) => DisplayPlacement.CenterOn(new WindowInteropHelper(w).Handle, d);
            w.Show();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += (_, _) => { timer.Stop(); w.Close(); };
            timer.Start();
        }
    }
}
