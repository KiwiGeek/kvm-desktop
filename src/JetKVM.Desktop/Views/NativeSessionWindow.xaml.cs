using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using JetKVM.Desktop.Core;
using JetKVM.Desktop.Input;
using JetKVM.Desktop.Native;

namespace JetKVM.Desktop.Views;

/// <summary>
/// Daily native session: toolbar, full screen, Windows-shortcut capture, Ctrl+Alt+Del,
/// and a Close control that stays reachable (Alt+F4 works while shortcut capture is off).
/// </summary>
public partial class NativeSessionWindow : Window, IKeyboardSink
{
    private readonly bool _startFullscreen;
    private readonly KeyForwarder _forwarder;
    private readonly DispatcherTimer _barTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer _clipTimer = new() { Interval = TimeSpan.FromMilliseconds(750) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };

    private NativeJetKvmSession? _session;
    private WriteableBitmap? _bitmap;
    private nint _hwnd;
    private int _videoWidth;
    private int _videoHeight;
    private bool _closed;
    private bool _inputReady;
    private bool _mouseCapture;
    private byte _buttons;
    private string? _typedPassword;
    private string? _displayOverride;
    private DecodedPicture? _pendingPicture;
    private string _pendingLabel = "";
    private int _presentPosted;
    private WindowState _restoreState = WindowState.Normal;
    private NativeMethods.RECT? _restoreRect;
    private int _barHoverTicks;
    private int _barAwayTicks;

    /// <param name="display">Display for full screen, overriding the device's saved choice.</param>
    public NativeSessionWindow(Device device, bool fullscreen, string? display = null)
    {
        InitializeComponent();
        Device = device;
        _startFullscreen = fullscreen;
        _displayOverride = display;

        Title = $"{device.DisplayName} — JetKVM";
        DeviceNameText.Text = device.DisplayName;
        BarTitle.Text = device.DisplayName;
        StatusText.Text = device.Host;
        KeysToggle.IsChecked = BarKeysToggle.IsChecked = device.CaptureSystemKeys;
        CursorToggle.IsChecked = BarCursorToggle.IsChecked = device.HideLocalCursor;
        ToolbarIcon.Show(device.Icon, device.IconColor);
        try { Icon = DeviceIcons.RenderTile(device); } catch (Exception ex) { Log.Error("Render window icon", ex); }
        ApplyLocalCursor();

        _forwarder = new KeyForwarder
        {
            CaptureEnabled = () => KeysToggle.IsChecked == true && _inputReady && IsActive && PasswordPanel.Visibility != Visibility.Visible,
            Forward = k =>
            {
                if (k.Repeat) return;
                _session?.SendKey(k.Code, press: k.Type == "keydown");
            },
            OnHotkey = OnHotkey,
        };

        _barTimer.Tick += OnBarTimerTick;
        _clipTimer.Tick += (_, _) => UpdateClip();
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastPopup.IsOpen = false; };

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Activated += OnActivated;
        Deactivated += OnDeactivated;
        Closed += OnClosed;
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
    }

    public Device Device { get; }

    public bool IsFullscreen { get; private set; }

    nint IKeyboardSink.WindowHandle => _hwnd;

    bool IKeyboardSink.OnKey(RawKey key) => !_closed && _forwarder.OnKey(key);

    /// <summary>The display choice in effect: from the command line/link, else the device's setting.</summary>
    public string? DisplaySpec => _displayOverride ?? Device.FullscreenDisplay;

    /// <summary>Switches to another display choice (e.g. from a second launch); moves now if asked.</summary>
    public void UseDisplay(string display, bool moveNow)
    {
        _displayOverride = display;
        if (!moveNow || FindDisplay(out _) is not { } d || DisplayPlacement.IsOn(_hwnd, d)) return;
        if (IsFullscreen)
        {
            SetFullscreen(false);
            SetFullscreen(true);
        }
        else
        {
            DisplayPlacement.CenterOn(_hwnd, d);
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        var dark = 1;
        NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        KeyboardHook.Register(this);

        if (FindDisplay(out _) is { } display && !DisplayPlacement.IsOn(_hwnd, display))
            DisplayPlacement.CenterOn(_hwnd, display);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_startFullscreen) SetFullscreen(true);
        Focus();
        VideoImage.Focus();
        await ConnectAsync();
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        if (_inputReady) VideoImage.Focus();
        if (_mouseCapture) UpdateClip();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        _forwarder.Reset();
        NativeMethods.ClipCursorNull(0);
        FullscreenBar.IsOpen = false;
        ToastPopup.IsOpen = false;
        ReleasePointer();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        KeyboardHook.Unregister(this);
        NativeMethods.ClipCursorNull(0);
        _barTimer.Stop();
        _clipTimer.Stop();
        _toastTimer.Stop();
        FullscreenBar.IsOpen = false;
        ToastPopup.IsOpen = false;
        _session?.Dispose();
        _session = null;
        Interlocked.Exchange(ref _pendingPicture, null)?.Dispose();
    }

    private DisplayInfo? FindDisplay(out string? missing)
    {
        missing = null;
        var spec = DisplaySpec;
        if (string.IsNullOrWhiteSpace(spec)) return null;
        var d = Displays.Find(spec);
        if (d == null)
        {
            missing = spec;
            Log.Info($"Display {spec} not found; using the current display");
        }
        return d;
    }

    private async Task ConnectAsync()
    {
        _inputReady = false;
        _session?.Dispose();
        _session = new NativeJetKvmSession(Device);
        _session.StatusChanged += s => Dispatcher.BeginInvoke(() => ApplyStatus(s));
        _session.NeedPassword += () => Dispatcher.BeginInvoke(ShowPassword);
        _session.FrameReady += OnFrameReady;
        ShowBusy("Connecting…", $"Signing in to {Device.Host}");
        await _session.StartAsync(_typedPassword);
    }

    private void ApplyStatus(NativeSessionStatus status)
    {
        if (_closed) return;
        if (status.Kind == "password")
        {
            ShowPassword();
            if (!string.IsNullOrWhiteSpace(status.Message))
                PanelMessage.Text = status.Message;
            return;
        }
        if (status.Kind == "error")
        {
            _inputReady = false;
            ShowError(status.Title, status.Message);
            return;
        }
        if (_bitmap == null)
            ShowBusy(status.Title, status.Message);
        else
            SetStatus("OnlineBrush", status.Message);
    }

    private void OnFrameReady(DecodedPicture picture, string label)
    {
        if (_closed)
        {
            picture.Dispose();
            return;
        }
        var previous = Interlocked.Exchange(ref _pendingPicture, picture);
        previous?.Dispose();
        _pendingLabel = label;
        if (Interlocked.CompareExchange(ref _presentPosted, 1, 0) == 0)
            Dispatcher.BeginInvoke(PresentPending, DispatcherPriority.Render);
    }

    private void PresentPending()
    {
        var picture = Interlocked.Exchange(ref _pendingPicture, null);
        var label = _pendingLabel;
        Interlocked.Exchange(ref _presentPosted, 0);
        if (picture != null)
        {
            try { ShowFrame(picture, label); }
            finally { picture.Dispose(); }
        }
        if (_pendingPicture != null && Interlocked.CompareExchange(ref _presentPosted, 1, 0) == 0)
            Dispatcher.BeginInvoke(PresentPending, DispatcherPriority.Render);
    }

    private void ShowFrame(DecodedPicture picture, string label)
    {
        if (_closed) return;
        if (_bitmap == null || _videoWidth != picture.Width || _videoHeight != picture.Height)
        {
            _videoWidth = picture.Width;
            _videoHeight = picture.Height;
            _bitmap = new WriteableBitmap(picture.Width, picture.Height, 96, 96, PixelFormats.Bgra32, null);
            VideoImage.Source = _bitmap;
        }
        _bitmap.Lock();
        try
        {
            unsafe
            {
                var dest = (byte*)_bitmap.BackBuffer;
                var destStride = _bitmap.BackBufferStride;
                var srcStride = picture.Width * 4;
                if (destStride == srcStride)
                {
                    Marshal.Copy(picture.Bgra, 0, (nint)dest, picture.ByteCount);
                }
                else
                {
                    for (var y = 0; y < picture.Height; y++)
                        Marshal.Copy(picture.Bgra, y * srcStride, (nint)(dest + y * destStride), srcStride);
                }
            }
            _bitmap.AddDirtyRect(new Int32Rect(0, 0, picture.Width, picture.Height));
        }
        finally
        {
            _bitmap.Unlock();
        }
        var first = !_inputReady;
        StatusPanel.Visibility = Visibility.Collapsed;
        _inputReady = true;
        if (StatusText.Text != label) SetStatus("OnlineBrush", label);
        if (first && IsActive) VideoImage.Focus();
    }

    private void ShowBusy(string title, string message)
    {
        StatusPanel.Visibility = Visibility.Visible;
        Spinner.Visibility = Visibility.Visible;
        PanelTitle.Text = title;
        PanelMessage.Text = message;
        PasswordPanel.Visibility = Visibility.Collapsed;
        PanelButtons.Visibility = Visibility.Collapsed;
        SetStatus("PendingBrush", message);
    }

    private void ShowError(string title, string message)
    {
        StatusPanel.Visibility = Visibility.Visible;
        Spinner.Visibility = Visibility.Collapsed;
        PanelTitle.Text = title;
        PanelMessage.Text = message;
        PasswordPanel.Visibility = Visibility.Collapsed;
        PanelButtons.Visibility = Visibility.Visible;
        SetStatus("OfflineBrush", title);
    }

    private void ShowPassword()
    {
        StatusPanel.Visibility = Visibility.Visible;
        Spinner.Visibility = Visibility.Collapsed;
        PanelTitle.Text = "Password required";
        PanelMessage.Text = $"Enter the password for {Device.DisplayName}.";
        PasswordPanel.Visibility = Visibility.Visible;
        PanelButtons.Visibility = Visibility.Visible;
        RetryButton.Content = "Sign in";
        SetStatus("PendingBrush", "Password required");
        PasswordInput.Focus();
    }

    private void SetStatus(string brushKey, string text)
    {
        StatusDot.Fill = (Brush)FindResource(brushKey);
        StatusText.Text = text;
    }

    private void PersistDevice(Action<Device> change)
    {
        change(Device);
        var stored = DeviceStore.Default.Load().FirstOrDefault(d => d.Id == Device.Id);
        if (stored == null) return;
        change(stored);
        DeviceStore.Default.Upsert(stored);
    }

    private async void OnRetryClick(object sender, RoutedEventArgs e)
    {
        if (PasswordPanel.Visibility == Visibility.Visible)
        {
            _typedPassword = PasswordInput.Password;
            if (RememberCheck.IsChecked == true && !string.IsNullOrEmpty(_typedPassword))
            {
                Device.SetPassword(_typedPassword);
                var stored = DeviceStore.Default.Load().FirstOrDefault(d => d.Id == Device.Id);
                if (stored != null)
                {
                    stored.ProtectedPassword = Device.ProtectedPassword;
                    DeviceStore.Default.Upsert(stored);
                }
            }
        }
        RetryButton.Content = "Try again";
        await ConnectAsync();
    }

    private async void OnReconnectClick(object sender, RoutedEventArgs e)
    {
        await ConnectAsync();
        VideoImage.Focus();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private async void OnPasswordKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OnRetryClick(sender, e);
            await Task.CompletedTask;
        }
    }

    private bool OnHotkey(HostHotkey hotkey)
    {
        switch (hotkey)
        {
            case HostHotkey.ToggleFullscreen:
                Dispatcher.BeginInvoke(() => SetFullscreen(!IsFullscreen));
                return true;
            case HostHotkey.ToggleMouseCapture:
                Dispatcher.BeginInvoke(() => SetMouseCapture(!_mouseCapture));
                return true;
            case HostHotkey.SendCtrlAltDel:
                Dispatcher.BeginInvoke(SendCtrlAltDel);
                return true;
            case HostHotkey.ReleaseInput:
                Dispatcher.BeginInvoke(() =>
                {
                    if (_mouseCapture) SetMouseCapture(false);
                    else if (IsFullscreen) SetFullscreen(false);
                });
                return true;
        }
        return false;
    }

    private void SendCtrlAltDel()
    {
        _session?.SendCtrlAltDel();
        if (IsActive) VideoImage.Focus();
    }

    private void OnCtrlAltDelClick(object sender, RoutedEventArgs e) => SendCtrlAltDel();

    private void OnKeysToggleClick(object sender, RoutedEventArgs e)
    {
        var on = ((ToggleButton)sender).IsChecked == true;
        KeysToggle.IsChecked = BarKeysToggle.IsChecked = on;
        _forwarder.Reset();
        PersistDevice(d => d.CaptureSystemKeys = on);
        ShowToast(on
            ? "Windows shortcuts (Win, Alt+Tab, …) now go to the target. Use Close or turn this off to leave."
            : "Windows shortcuts now stay on this PC. Close or Alt+F4 will leave this session.");
        VideoImage.Focus();
    }

    private void OnCursorToggleClick(object sender, RoutedEventArgs e)
    {
        var on = ((ToggleButton)sender).IsChecked == true;
        CursorToggle.IsChecked = BarCursorToggle.IsChecked = on;
        PersistDevice(d => d.HideLocalCursor = on);
        ApplyLocalCursor();
        ShowToast(on ? "This PC's mouse pointer is now hidden over the remote screen." : "This PC's mouse pointer is shown over the remote screen.");
        VideoImage.Focus();
    }

    public void SetFullscreen(bool on)
    {
        if (on == IsFullscreen) return;
        IsFullscreen = on;
        if (on)
        {
            _restoreState = WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            Toolbar.Visibility = Visibility.Collapsed;
            WindowState = WindowState.Normal;
            _restoreRect = null;
            var target = FindDisplay(out var missing);
            if (target != null && !DisplayPlacement.IsOn(_hwnd, target) && NativeMethods.GetWindowRect(_hwnd, out var before))
            {
                _restoreRect = before;
                DisplayPlacement.CenterOn(_hwnd, target);
            }
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            _barTimer.Start();
            ShowToast(missing != null
                ? $"{Displays.Describe(missing)} isn't connected, so full screen is on this display. Press Ctrl+Alt+Enter to leave."
                : "Full screen — move the mouse to the top edge for controls, or press Ctrl+Alt+Enter to leave.");
        }
        else
        {
            _barTimer.Stop();
            FullscreenBar.IsOpen = false;
            Toolbar.Visibility = Visibility.Visible;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            if (_restoreRect is { } r) DisplayPlacement.Restore(_hwnd, r);
            _restoreRect = null;
            WindowState = _restoreState;
        }
        if (_mouseCapture) Dispatcher.BeginInvoke(UpdateClip, DispatcherPriority.Background);
        if (IsActive) VideoImage.Focus();
    }

    private void OnFullscreenClick(object sender, RoutedEventArgs e) => SetFullscreen(!IsFullscreen);

    private void OnBarTimerTick(object? sender, EventArgs e)
    {
        var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!IsFullscreen || !IsActive || !NativeMethods.GetCursorPos(out var pt)
            || !NativeMethods.GetMonitorInfo(NativeMethods.MonitorFromWindow(_hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST), ref mi))
        {
            _barHoverTicks = 0;
            return;
        }
        var wr = mi.rcMonitor;
        var width = wr.Right - wr.Left;
        if (!FullscreenBar.IsOpen)
        {
            var inZone = pt.Y <= wr.Top + 3 && pt.X >= wr.Left + width * 0.2 && pt.X <= wr.Right - width * 0.2;
            _barHoverTicks = inZone ? _barHoverTicks + 1 : 0;
            if (_barHoverTicks >= 5) OpenBar();
            return;
        }
        var bar = FullscreenBar.Child;
        var near = false;
        if (bar is FrameworkElement fe && PresentationSource.FromVisual(fe) != null)
        {
            var tl = fe.PointToScreen(new Point(0, 0));
            var br = fe.PointToScreen(new Point(fe.ActualWidth, fe.ActualHeight));
            near = pt.X >= tl.X - 40 && pt.X <= br.X + 40 && pt.Y <= br.Y + 40;
        }
        _barAwayTicks = near ? 0 : _barAwayTicks + 1;
        if (_barAwayTicks >= 8) FullscreenBar.IsOpen = false;
    }

    private void OpenBar()
    {
        _barHoverTicks = 0;
        _barAwayTicks = 0;
        FullscreenBar.Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        FullscreenBar.HorizontalOffset = Math.Max(0, (Root.ActualWidth - FullscreenBar.Child.DesiredSize.Width) / 2);
        FullscreenBar.VerticalOffset = 0;
        FullscreenBar.IsOpen = true;
    }

    private void OnBarMouseLeave(object sender, MouseEventArgs e) => _barAwayTicks = Math.Max(_barAwayTicks, 4);

    private void SetMouseCapture(bool on)
    {
        _mouseCapture = on;
        MouseToggle.IsChecked = BarMouseToggle.IsChecked = on;
        if (on)
        {
            _clipTimer.Start();
            UpdateClip();
            ShowToast("Mouse is kept inside the remote screen. Press Ctrl+Alt+Home to release it.");
        }
        else
        {
            _clipTimer.Stop();
            NativeMethods.ClipCursorNull(0);
        }
        if (IsActive) VideoImage.Focus();
    }

    private void OnMouseToggleClick(object sender, RoutedEventArgs e) =>
        SetMouseCapture(((ToggleButton)sender).IsChecked == true);

    private void UpdateClip()
    {
        if (!_mouseCapture || !IsActive || !_inputReady || _closed)
        {
            NativeMethods.ClipCursorNull(0);
            return;
        }
        if (!TryVideoScreenRect(out var rect)) return;
        if (rect.Right - rect.Left > 8 && rect.Bottom - rect.Top > 8)
            NativeMethods.ClipCursor(ref rect);
    }

    private bool TryVideoScreenRect(out NativeMethods.RECT rect)
    {
        rect = default;
        if (VideoImage.ActualWidth <= 0 || VideoImage.ActualHeight <= 0 || _videoWidth <= 0 || _videoHeight <= 0)
            return false;
        GetLetterbox(out var offsetX, out var offsetY, out var effectiveW, out var effectiveH);
        var origin = VideoImage.PointToScreen(new Point(offsetX, offsetY));
        var far = VideoImage.PointToScreen(new Point(offsetX + effectiveW, offsetY + effectiveH));
        rect = new NativeMethods.RECT
        {
            Left = (int)Math.Ceiling(origin.X),
            Top = (int)Math.Ceiling(origin.Y),
            Right = (int)Math.Floor(far.X),
            Bottom = (int)Math.Floor(far.Y),
        };
        return true;
    }

    private void ShowToast(string text)
    {
        if (_closed) return;
        ToastText.Text = text;
        ToastPopup.Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = ToastPopup.Child.DesiredSize;
        ToastPopup.IsOpen = false;
        ToastPopup.HorizontalOffset = Math.Max(0, (Root.ActualWidth - size.Width) / 2);
        ToastPopup.VerticalOffset = Math.Max(0, Root.ActualHeight - size.Height - 32);
        ToastPopup.IsOpen = IsVisible && WindowState != WindowState.Minimized;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(text.Length / 18.0, 3, 8));
        _toastTimer.Start();
    }

    private void ApplyLocalCursor()
    {
        VideoImage.Cursor = CursorToggle.IsChecked == true ? Cursors.None : Cursors.Arrow;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (PasswordPanel.Visibility == Visibility.Visible) return;
        if (_forwarder.IsForwarding)
        {
            e.Handled = true;
            return;
        }
        // Leave system shortcuts and Alt+F4 on this PC while capture is off, so Close stays possible.
        if (KeysToggle.IsChecked != true && IsLocalSystemShortcut(e)) return;
        var code = HidProtocol.CodeFromKey(e.Key, e.SystemKey);
        if (code == null) return;
        e.Handled = true;
        if (!e.IsRepeat) _session?.SendKey(code, press: true);
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (PasswordPanel.Visibility == Visibility.Visible) return;
        if (_forwarder.IsForwarding)
        {
            e.Handled = true;
            return;
        }
        if (KeysToggle.IsChecked != true && IsLocalSystemShortcut(e)) return;
        var code = HidProtocol.CodeFromKey(e.Key, e.SystemKey);
        if (code == null) return;
        e.Handled = true;
        _session?.SendKey(code, press: false);
    }

    private static bool IsLocalSystemShortcut(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LWin or Key.RWin or Key.Snapshot or Key.PrintScreen) return true;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && key is Key.Tab or Key.Escape or Key.Space or Key.F4) return true;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && key == Key.Escape) return true;
        return false;
    }

    private void OnVideoMouseEnter(object sender, MouseEventArgs e) => ApplyLocalCursor();

    private void OnVideoMouseMove(object sender, MouseEventArgs e) => SendMouse(e);

    private void OnVideoMouseDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        VideoImage.Focus();
        VideoImage.CaptureMouse();
        SendMouse(e);
    }

    private void OnVideoMouseUp(object sender, MouseButtonEventArgs e)
    {
        SendMouse(e);
        if (e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released
            && e.MiddleButton == MouseButtonState.Released)
            VideoImage.ReleaseMouseCapture();
    }

    private void OnVideoMouseLeave(object sender, MouseEventArgs e)
    {
        if (!VideoImage.IsMouseCaptured)
            ReleasePointer();
    }

    private void OnVideoMouseWheel(object sender, MouseWheelEventArgs e)
    {
        _session?.SendWheel(e.Delta, 0);
        e.Handled = true;
    }

    private void ReleasePointer()
    {
        _buttons = 0;
        _session?.ReleaseButtons();
    }

    private void SendMouse(MouseEventArgs e)
    {
        if (_session == null || _videoWidth <= 0 || VideoImage.ActualWidth <= 0) return;
        var pos = e.GetPosition(VideoImage);
        MapToHid(pos, out var x, out var y);
        _buttons = 0;
        if (e.LeftButton == MouseButtonState.Pressed) _buttons |= 1;
        if (e.RightButton == MouseButtonState.Pressed) _buttons |= 2;
        if (e.MiddleButton == MouseButtonState.Pressed) _buttons |= 4;
        _session.SendPointer(x, y, _buttons);
    }

    private void MapToHid(Point pos, out int x, out int y)
    {
        GetLetterbox(out var offsetX, out var offsetY, out var effectiveW, out var effectiveH);
        var clampedX = Math.Min(Math.Max(offsetX, pos.X), offsetX + effectiveW);
        var clampedY = Math.Min(Math.Max(offsetY, pos.Y), offsetY + effectiveH);
        x = (int)Math.Round((clampedX - offsetX) / effectiveW * 32767);
        y = (int)Math.Round((clampedY - offsetY) / effectiveH * 32767);
    }

    private void GetLetterbox(out double offsetX, out double offsetY, out double effectiveW, out double effectiveH)
    {
        var viewW = VideoImage.ActualWidth;
        var viewH = VideoImage.ActualHeight;
        var streamAspect = _videoWidth / (double)_videoHeight;
        var viewAspect = viewW / viewH;
        effectiveW = viewW;
        effectiveH = viewH;
        offsetX = 0;
        offsetY = 0;
        if (viewAspect > streamAspect)
        {
            effectiveW = viewH * streamAspect;
            offsetX = (viewW - effectiveW) / 2;
        }
        else if (viewAspect < streamAspect)
        {
            effectiveH = viewW / streamAspect;
            offsetY = (viewH - effectiveH) / 2;
        }
    }
}
