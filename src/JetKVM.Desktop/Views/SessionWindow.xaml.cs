using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using JetKVM.Desktop.Core;
using JetKVM.Desktop.Input;
using JetKVM.Desktop.Web;
using Microsoft.Web.WebView2.Core;
using Wpf.Ui.Controls;

namespace JetKVM.Desktop.Views;

/// <summary>
/// One remote session: native chrome around a WebView2 that runs the JetKVM's own web UI
/// (WebRTC video/audio, HID over data channels). The native side adds sign-in, full screen,
/// Windows-shortcut capture, mouse confinement, clipboard/file helpers and audio routing.
/// </summary>
public partial class SessionWindow : Window, IKeyboardSink
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly bool _startFullscreen;
    private readonly KeyForwarder _forwarder;
    private readonly Dictionary<int, TaskCompletionSource<JsonElement?>> _waiters = [];
    private readonly DispatcherTimer _barTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer _clipTimer = new() { Interval = TimeSpan.FromMilliseconds(750) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };

    private CoreWebView2? _core;
    private nint _hwnd;
    private int _nextId;
    private bool _closed;
    private bool _webReady;
    private bool _pageEditable;
    private bool _guestClipboard;
    private bool _pageAudio;
    private bool _videoActive;
    private string _pagePath = "";
    private bool _mouseCapture;
    private DateTime _lastLogin = DateTime.MinValue;
    private WindowState _restoreState = WindowState.Normal;
    private int _barHoverTicks;
    private int _barAwayTicks;
    private bool _connecting;
    private string? _displayOverride;
    private NativeMethods.RECT? _restoreRect;

    /// <param name="display">Display for full screen, overriding the device's saved choice.</param>
    public SessionWindow(Device device, bool fullscreen, string? display = null)
    {
        InitializeComponent();
        Device = device;
        _startFullscreen = fullscreen;
        _displayOverride = display;

        Title = $"{device.DisplayName} — JetKVM";
        DeviceNameText.Text = device.DisplayName;
        BarTitle.Text = device.DisplayName;
        StatusText.Text = device.Host;
        KeysToggle.IsChecked = device.CaptureSystemKeys;
        CursorToggle.IsChecked = BarCursorToggle.IsChecked = device.HideLocalCursor;
        UpdateAudioUi();
        ToolbarIcon.Show(device.Icon, device.IconColor, device.IconImage);
        try { Icon = DeviceIcons.RenderTile(device); } catch (Exception ex) { Log.Error("Render window icon", ex); }

        _forwarder = new KeyForwarder
        {
            CaptureEnabled = () => KeysToggle.IsChecked == true && _webReady && !_pageEditable && IsActive,
            Forward = k => Post(new { t = "key", type = k.Type, code = k.Code, key = k.Key, ctrl = k.Ctrl, shift = k.Shift, alt = k.Alt, repeat = k.Repeat }),
            OnHotkey = OnHotkey,
        };

        _barTimer.Tick += OnBarTimerTick;
        _clipTimer.Tick += (_, _) => _ = UpdateClipAsync();
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastPopup.IsOpen = false; };

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Activated += OnActivated;
        Deactivated += OnDeactivated;
        Closed += OnClosed;
    }

    public Device Device { get; }

    public bool IsFullscreen { get; private set; }

    nint IKeyboardSink.WindowHandle => _hwnd;

    bool IKeyboardSink.OnKey(RawKey key) => _webReady && !_closed && _forwarder.OnKey(key);

    // ------------------------------------------------------------------ lifecycle

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        var dark = 1;
        NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        KeyboardHook.Register(this);

        // Open on the chosen display (full screen, if asked for, then happens there too).
        if (FindDisplay(out _) is { } display && !DisplayPlacement.IsOn(_hwnd, display))
            DisplayPlacement.CenterOn(_hwnd, display);
    }

    /// <summary>The display choice in effect: from the command line/link, else the device's setting.</summary>
    public string? DisplaySpec => _displayOverride ?? Device.FullscreenDisplay;

    /// <summary>The chosen display, or null for "whichever the window is on" (or if it isn't connected).</summary>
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

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_startFullscreen) SetFullscreen(true);
        try
        {
            await InitializeWebViewAsync();
        }
        catch (Exception ex)
        {
            Log.Error("WebView2 initialisation failed", ex);
            ShowPanel(PanelKind.Error, "Couldn't start the video engine", ex.Message);
            return;
        }
        await ConnectAsync();
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        if (_webReady) WebView.Focus();
        if (_mouseCapture) _ = UpdateClipAsync();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        _forwarder.Reset();
        NativeMethods.ClipCursorNull(0);
        FullscreenBar.IsOpen = false;
        ToastPopup.IsOpen = false;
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
        foreach (var w in _waiters.Values) w.TrySetResult(null);
        _waiters.Clear();
        try { WebView.Dispose(); } catch (Exception ex) { Log.Error("WebView dispose", ex); }
    }

    private async Task InitializeWebViewAsync()
    {
        var env = await WebViewHost.GetEnvironmentAsync();
        await WebView.EnsureCoreWebView2Async(env);
        if (_closed) return;
        _core = WebView.CoreWebView2;

        var s = _core.Settings;
        s.AreBrowserAcceleratorKeysEnabled = false; // F5, Ctrl+F, Ctrl+P, ... go to the target, not the browser
        s.AreDefaultContextMenusEnabled = WebViewHost.DevToolsEnabled;
        s.AreDevToolsEnabled = WebViewHost.DevToolsEnabled;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPinchZoomEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;

        _core.IsMuted = !Device.AudioEnabled;
        await _core.AddScriptToExecuteOnDocumentCreatedAsync(WebViewHost.BridgeScript);

        _core.WebMessageReceived += OnWebMessage;
        _core.NavigationStarting += OnNavigationStarting;
        _core.NavigationCompleted += OnNavigationCompleted;
        _core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            OpenExternal(e.Uri);
        };
        _core.ServerCertificateErrorDetected += (_, e) =>
        {
            // The JetKVM uses a self-signed certificate when TLS is on; trust it for this device only.
            if (Uri.TryCreate(e.RequestUri, UriKind.Absolute, out var u) && IsDeviceOrigin(u))
                e.Action = CoreWebView2ServerCertificateErrorAction.AlwaysAllow;
        };
        _core.PermissionRequested += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) || !IsDeviceOrigin(u)) return;
            if (e.PermissionKind is CoreWebView2PermissionKind.ClipboardRead or CoreWebView2PermissionKind.Autoplay
                or CoreWebView2PermissionKind.MultipleAutomaticDownloads or CoreWebView2PermissionKind.FileReadWrite)
                e.State = CoreWebView2PermissionState.Allow;
        };
        _core.ContainsFullScreenElementChanged += (_, _) =>
        {
            // The JetKVM UI's own full-screen button: mirror it at the window level.
            var pageFs = _core.ContainsFullScreenElement;
            if (pageFs != IsFullscreen) SetFullscreen(pageFs);
        };
        _core.ProcessFailed += (_, e) =>
        {
            Log.Error($"WebView2 process failed: {e.ProcessFailedKind} {e.Reason}");
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
                or CoreWebView2ProcessFailedKind.BrowserProcessExited)
                ShowPanel(PanelKind.Error, "The session stopped unexpectedly", "Press Try again to reconnect.");
        };
    }

    // ------------------------------------------------------------------ connect / sign-in

    private async Task ConnectAsync(string? typedPassword = null)
    {
        if (_core == null || _closed || _connecting) return;
        _connecting = true;
        try
        {
            ShowPanel(PanelKind.Busy, "Connecting…", $"Signing in to {Device.Host}");
            Uri baseUri;
            try { baseUri = Device.BaseUri; }
            catch (UriFormatException)
            {
                ShowPanel(PanelKind.Error, "Invalid address", $"\"{Device.Host}\" isn't a valid IP address or host name.");
                return;
            }

            var status = await JetKvmApi.GetStatusAsync(baseUri);
            if (_closed) return;
            if (status == null)
            {
                ShowPanel(PanelKind.Error, "Can't reach the device",
                    $"Nothing answered at {baseUri.Authority}. Check that it's powered on and on the same network as this PC.");
                return;
            }

            if (status.IsSetup)
            {
                var password = typedPassword ?? Device.GetPassword();
                if (password == null)
                {
                    ShowPanel(PanelKind.Password, "Password required", $"Enter the password for {Device.DisplayName}.");
                    return;
                }
                var login = await JetKvmApi.LoginAsync(baseUri, password);
                if (_closed) return;
                if (!login.Success)
                {
                    var badPassword = login.Error?.Contains("password", StringComparison.OrdinalIgnoreCase) == true;
                    ShowPanel(badPassword ? PanelKind.Password : PanelKind.Error, "Sign-in failed", login.Error ?? "Unknown error");
                    return;
                }
                if (typedPassword != null)
                {
                    Device.SetPassword(typedPassword);
                    if (RememberCheck.IsChecked == true) PersistDevice(d => d.ProtectedPassword = Device.ProtectedPassword);
                }
                var cm = _core.CookieManager;
                foreach (var c in login.Cookies)
                {
                    var cookie = cm.CreateCookie(c.Name, c.Value, baseUri.Host, "/");
                    cookie.IsHttpOnly = true;
                    cookie.SameSite = CoreWebView2CookieSameSiteKind.Lax;
                    cookie.IsSecure = baseUri.Scheme == Uri.UriSchemeHttps;
                    cm.AddOrUpdateCookie(cookie);
                }
            }

            _lastLogin = DateTime.UtcNow;
            ShowPanel(PanelKind.Busy, "Connecting…", "Starting the video stream");
            _core.Navigate(baseUri.ToString());
            PersistDevice(d => d.LastConnected = DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            Log.Error("Connect failed", ex);
            ShowPanel(PanelKind.Error, "Couldn't connect", ex.Message);
        }
        finally
        {
            _connecting = false;
        }
    }

    private bool IsDeviceOrigin(Uri u)
    {
        try
        {
            var b = Device.BaseUri;
            return string.Equals(u.Host, b.Host, StringComparison.OrdinalIgnoreCase);
        }
        catch (UriFormatException) { return false; }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u)) return;
        if (u.Scheme is "about" or "data" or "blob") return;
        if (IsDeviceOrigin(u)) return;
        // Links to docs, the cloud dashboard, etc. open in the default browser.
        e.Cancel = true;
        OpenExternal(e.Uri);
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_closed) return;
        if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
        {
            ShowPanel(PanelKind.Error, "Couldn't load the JetKVM", $"The page failed to load ({e.WebErrorStatus}).");
            return;
        }
        if (e.IsSuccess) ShowWebView();
    }

    private void PersistDevice(Action<Device> change)
    {
        change(Device);
        var stored = DeviceStore.Default.Load().FirstOrDefault(d => d.Id == Device.Id);
        if (stored == null) return; // unsaved quick-connect device
        change(stored);
        DeviceStore.Default.Upsert(stored);
    }

    // ------------------------------------------------------------------ status panel

    private enum PanelKind { Busy, Error, Password }

    private void ShowPanel(PanelKind kind, string title, string message)
    {
        if (_closed) return;
        _webReady = false;
        _forwarder.Reset();
        if (_mouseCapture) SetMouseCapture(false);
        WebView.Visibility = Visibility.Hidden;
        StatusPanel.Visibility = Visibility.Visible;
        Spinner.Visibility = kind == PanelKind.Busy ? Visibility.Visible : Visibility.Collapsed;
        ErrorIcon.Visibility = kind == PanelKind.Error ? Visibility.Visible : Visibility.Collapsed;
        PasswordPanel.Visibility = kind == PanelKind.Password ? Visibility.Visible : Visibility.Collapsed;
        PanelButtons.Visibility = kind == PanelKind.Busy ? Visibility.Collapsed : Visibility.Visible;
        RetryButton.Content = kind == PanelKind.Password ? "Connect" : "Try again";
        PanelTitle.Text = title;
        PanelMessage.Text = message;
        SetStatus(kind == PanelKind.Busy ? "PendingBrush" : "OfflineBrush", kind == PanelKind.Busy ? "Connecting…" : title);
        if (kind == PanelKind.Password)
        {
            PasswordInput.Password = "";
            Dispatcher.BeginInvoke(() => PasswordInput.Focus(), DispatcherPriority.Input);
        }
    }

    private void ShowWebView()
    {
        StatusPanel.Visibility = Visibility.Collapsed;
        WebView.Visibility = Visibility.Visible;
        _forwarder.Reset();
        _webReady = true;
        if (IsFullscreen) Post(new { t = "immersive", on = true });
        if (Device.HideLocalCursor) Post(new { t = "hideCursor", on = true });
        if (IsActive) WebView.Focus();
    }

    private void SetStatus(string brushKey, string text)
    {
        StatusDot.Fill = (System.Windows.Media.Brush)FindResource(brushKey);
        StatusText.Text = text;
    }

    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        var typed = PasswordPanel.Visibility == Visibility.Visible ? PasswordInput.Password : null;
        if (PasswordPanel.Visibility == Visibility.Visible && string.IsNullOrEmpty(typed))
        {
            PasswordInput.Focus();
            return;
        }
        _ = ConnectAsync(typed);
    }

    private void OnPasswordKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnRetryClick(sender, e);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    // ------------------------------------------------------------------ bridge messaging

    private void Post(object message)
    {
        if (_core == null || _closed) return;
        try { _core.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json)); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Error("PostWebMessage failed", ex);
        }
    }

    private async Task<JsonElement?> RequestAsync(Dictionary<string, object?> message, TimeSpan timeout, List<object>? extras = null)
    {
        if (_core == null || _closed) return null;
        var id = ++_nextId;
        message["id"] = id;
        var tcs = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiters[id] = tcs;
        try
        {
            var json = JsonSerializer.Serialize(message, Json);
            if (extras is { Count: > 0 }) _core.PostWebMessageAsJson(json, extras);
            else _core.PostWebMessageAsJson(json);
            var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout));
            return done == tcs.Task ? tcs.Task.Result : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            Log.Error("Bridge request failed", ex);
            return null;
        }
        finally
        {
            _waiters.Remove(id);
        }
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_closed) return;
        if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var src) || !IsDeviceOrigin(src)) return;
        JsonElement m;
        try { m = JsonDocument.Parse(e.WebMessageAsJson).RootElement; }
        catch (JsonException) { return; }
        var t = m.TryGetProperty("t", out var tv) ? tv.GetString() : null;
        switch (t)
        {
            case "state":
                OnPageState(m);
                break;
            case "reply":
                if (m.TryGetProperty("id", out var idv) && idv.TryGetInt32(out var id) && _waiters.TryGetValue(id, out var w))
                    w.TrySetResult(m.TryGetProperty("result", out var r) ? r.Clone() : null);
                break;
            case "clipboard":
                if (m.TryGetProperty("text", out var text))
                    SetClipboardText(text.GetString() ?? "");
                break;
            case "log":
                Log.Info("page: " + (m.TryGetProperty("msg", out var msg) ? msg.GetString() : ""));
                break;
        }
    }

    private void OnPageState(JsonElement m)
    {
        bool B(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        int I(string name) => m.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : 0;

        _pageEditable = B("editable");
        _guestClipboard = B("guestClipboard");
        _pageAudio = B("audio");
        _videoActive = B("video");
        _pagePath = m.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";

        if (_pagePath.StartsWith("/login-local", StringComparison.Ordinal))
        {
            // Session expired (or cookie rejected): sign in again once, then ask for the password.
            if (DateTime.UtcNow - _lastLogin > TimeSpan.FromSeconds(30)) _ = ConnectAsync();
            else ShowPanel(PanelKind.Password, "Sign-in needed", "The device asked for its password again.");
            return;
        }
        if (!_webReady) return;

        if (_videoActive)
            SetStatus("OnlineBrush", $"Connected · {I("videoWidth")}×{I("videoHeight")}" + (_guestClipboard ? " · OS Services" : ""));
        else if (_pagePath.Contains("other-session", StringComparison.Ordinal))
            SetStatus("PendingBrush", "Another session is using this device");
        else
            SetStatus("PendingBrush", "Waiting for video…");

        if (_mouseCapture) _ = UpdateClipAsync();
    }

    // ------------------------------------------------------------------ keyboard hotkeys

    private bool OnHotkey(HostHotkey hotkey)
    {
        if (!_webReady) return false;
        switch (hotkey)
        {
            case HostHotkey.ToggleFullscreen:
                Dispatcher.BeginInvoke(() => SetFullscreen(!IsFullscreen));
                return true;
            case HostHotkey.ToggleMouseCapture:
                Dispatcher.BeginInvoke(() => SetMouseCapture(!_mouseCapture));
                return true;
            case HostHotkey.SendCtrlAltDel:
                Post(new { t = "ctrlAltDel" });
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

    // ------------------------------------------------------------------ full screen

    public void SetFullscreen(bool on)
    {
        if (on == IsFullscreen) return;
        IsFullscreen = on;
        if (on)
        {
            _restoreState = WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            Toolbar.Visibility = Visibility.Collapsed;
            // Normal → borderless → Maximized makes WPF cover the whole monitor, taskbar included.
            WindowState = WindowState.Normal;
            _restoreRect = null;
            var target = FindDisplay(out var missing);
            if (target != null && !DisplayPlacement.IsOn(_hwnd, target) && NativeMethods.GetWindowRect(_hwnd, out var before))
            {
                // Maximising fills the display the window is on, so move it to the chosen one first.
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
            // Back to the display the window came from.
            if (_restoreRect is { } r) DisplayPlacement.Restore(_hwnd, r);
            _restoreRect = null;
            WindowState = _restoreState;
            if (_core?.ContainsFullScreenElement == true)
                _ = _core.ExecuteScriptAsync("document.fullscreenElement && document.exitFullscreen().catch(() => {})");
        }
        // Make the remote screen fill the window (unless the page is already in element full screen).
        if (_webReady) Post(new { t = "immersive", on });
        if (_mouseCapture) Dispatcher.BeginInvoke(() => _ = UpdateClipAsync(), DispatcherPriority.Background);
        if (IsActive && _webReady) WebView.Focus();
    }

    private void OnFullscreenClick(object sender, RoutedEventArgs e) => SetFullscreen(!IsFullscreen);

    private void OnBarTimerTick(object? sender, EventArgs e)
    {
        // Use the monitor bounds: a maximised borderless window's own rect overhangs the screen edges.
        var mi = new NativeMethods.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>() };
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
        // Close once the cursor has been away from the bar for a moment.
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

    // ------------------------------------------------------------------ mouse confinement

    private void SetMouseCapture(bool on)
    {
        _mouseCapture = on;
        MouseToggle.IsChecked = BarMouseToggle.IsChecked = on;
        if (on)
        {
            _clipTimer.Start();
            _ = UpdateClipAsync();
            ShowToast("Mouse is kept inside the remote screen. Press Ctrl+Alt+Home to release it.");
        }
        else
        {
            _clipTimer.Stop();
            NativeMethods.ClipCursorNull(0);
        }
        if (_webReady && IsActive) WebView.Focus();
    }

    private void OnMouseToggleClick(object sender, RoutedEventArgs e) =>
        SetMouseCapture(((ToggleButton)sender).IsChecked == true);

    private async Task UpdateClipAsync()
    {
        if (!_mouseCapture || !IsActive || !_webReady || _closed)
        {
            NativeMethods.ClipCursorNull(0);
            return;
        }
        var origin = WebView.PointToScreen(new Point(0, 0));
        var far = WebView.PointToScreen(new Point(WebView.ActualWidth, WebView.ActualHeight));
        var rect = new NativeMethods.RECT
        {
            Left = (int)Math.Ceiling(origin.X), Top = (int)Math.Ceiling(origin.Y),
            Right = (int)Math.Floor(far.X), Bottom = (int)Math.Floor(far.Y),
        };

        var r = await RequestAsync(new() { ["t"] = "videoRect" }, TimeSpan.FromSeconds(1));
        if (r is { ValueKind: JsonValueKind.Object } v && v.TryGetProperty("w", out var w) && w.GetDouble() > 4)
        {
            var dpr = v.GetProperty("dpr").GetDouble();
            var x = origin.X + v.GetProperty("x").GetDouble() * dpr;
            var y = origin.Y + v.GetProperty("y").GetDouble() * dpr;
            var vw = w.GetDouble() * dpr;
            var vh = v.GetProperty("h").GetDouble() * dpr;
            rect = new NativeMethods.RECT
            {
                Left = (int)Math.Ceiling(x), Top = (int)Math.Ceiling(y),
                Right = (int)Math.Floor(x + vw), Bottom = (int)Math.Floor(y + vh),
            };
        }
        if (!_mouseCapture || !IsActive) return; // changed while we waited
        if (rect.Right - rect.Left > 8 && rect.Bottom - rect.Top > 8)
            NativeMethods.ClipCursor(ref rect);
    }

    // ------------------------------------------------------------------ toolbar actions

    private async void OnPasteClick(object sender, RoutedEventArgs e)
    {
        if (!_webReady) return;
        var text = GetClipboardText();
        if (string.IsNullOrEmpty(text))
        {
            ShowToast("Your clipboard has no text to paste.");
            return;
        }
        WebView.Focus();
        if (!_guestClipboard && text.Length > 200)
            ShowToast($"Typing {text.Length:N0} characters on the target…");
        var timeout = TimeSpan.FromSeconds(15 + text.Length * 0.06);
        var r = await RequestAsync(new() { ["t"] = "paste", ["text"] = text, ["allowTyping"] = true, ["delay"] = 12 }, timeout);
        if (r is not { ValueKind: JsonValueKind.Object } res) return;
        var mode = res.TryGetProperty("mode", out var mv) ? mv.GetString() : null;
        if (mode == "typed")
        {
            var skipped = res.TryGetProperty("skipped", out var sv) && sv.TryGetInt32(out var n) ? n : 0;
            ShowToast(skipped > 0
                ? $"Typed your clipboard on the target. {skipped} character(s) were skipped: without OS Services only US-keyboard ASCII can be typed."
                : "Typed your clipboard on the target.");
        }
    }

    private async void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (!_webReady) return;
        if (!_guestClipboard)
        {
            ShowToast("Copying from the target needs the JetKVM OS Services app running on the target computer (JetKVM settings → OS Services).");
            return;
        }
        WebView.Focus();
        await RequestAsync(new() { ["t"] = "copy" }, TimeSpan.FromSeconds(5));
    }

    private async void OnSendFilesClick(object sender, RoutedEventArgs e)
    {
        if (!_webReady || _core == null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = $"Send files to {Device.DisplayName}" };
        if (dlg.ShowDialog(this) != true || dlg.FileNames.Length == 0) return;
        await SendFilesAsync(dlg.FileNames);
    }

    private async Task SendFilesAsync(IReadOnlyList<string> paths)
    {
        if (_core == null) return;
        List<object> handles;
        try
        {
            handles = paths.Select(p => (object)_core.Environment.CreateWebFileSystemFileHandle(p, CoreWebView2FileSystemHandlePermission.ReadOnly)).ToList();
        }
        catch (Exception ex)
        {
            Log.Error("Creating file handles failed", ex);
            ShowToast($"Couldn't read the files: {ex.Message}");
            return;
        }
        WebView.Focus();
        var r = await RequestAsync(new() { ["t"] = "files" }, TimeSpan.FromSeconds(20), handles);
        var status = r is { ValueKind: JsonValueKind.Object } v && v.TryGetProperty("status", out var s) ? s.GetString() : null;
        Log.Info($"Send files ({paths.Count}) → {status ?? "no reply"}");
        ShowToast(status switch
        {
            "sent" => paths.Count == 1 ? $"Sending {System.IO.Path.GetFileName(paths[0])}…" : $"Sending {paths.Count} files…",
            "unavailable" => "The target isn't accepting files. File transfer needs the JetKVM OS Services app on the target with file transfer turned on. To share a disk image or file as a USB drive, use Virtual media.",
            _ => "Couldn't start the file transfer.",
        });
    }

    private void OnVirtualMediaClick(object sender, RoutedEventArgs e) => NavigateInApp("/mount");

    private void OnSettingsClick(object sender, RoutedEventArgs e) => NavigateInApp("/settings");

    /// <summary>Client-side route change, so the live session isn't torn down by a page load.</summary>
    private void NavigateInApp(string path)
    {
        if (!_webReady || _core == null) return;
        var js = $$"""
            (() => {
              if (location.pathname === {{JsonSerializer.Serialize(path)}}) return;
              history.pushState({}, '', {{JsonSerializer.Serialize(path)}});
              window.dispatchEvent(new PopStateEvent('popstate', { state: history.state }));
            })();
            """;
        _ = _core.ExecuteScriptAsync(js);
        WebView.Focus();
    }

    private void OnCtrlAltDelClick(object sender, RoutedEventArgs e)
    {
        Post(new { t = "ctrlAltDel" });
        if (_webReady) WebView.Focus();
    }

    private void OnKeysToggleClick(object sender, RoutedEventArgs e)
    {
        var on = KeysToggle.IsChecked == true;
        _forwarder.Reset();
        PersistDevice(d => d.CaptureSystemKeys = on);
        ShowToast(on ? "Windows shortcuts (Win, Alt+Tab, …) now go to the target." : "Windows shortcuts now stay on this PC.");
        if (_webReady) WebView.Focus();
    }

    private void OnCursorToggleClick(object sender, RoutedEventArgs e)
    {
        var on = ((ToggleButton)sender).IsChecked == true;
        CursorToggle.IsChecked = BarCursorToggle.IsChecked = on;
        PersistDevice(d => d.HideLocalCursor = on);
        Post(new { t = "hideCursor", on });
        ShowToast(on ? "This PC's mouse pointer is now hidden over the remote screen." : "This PC's mouse pointer is shown over the remote screen.");
        if (_webReady) WebView.Focus();
    }

    private void OnAudioToggleClick(object sender, RoutedEventArgs e)
    {
        var on = ((ToggleButton)sender).IsChecked == true;
        PersistDevice(d => d.AudioEnabled = on);
        if (_core != null) _core.IsMuted = !on;
        UpdateAudioUi();
        if (on && _webReady && !_pageAudio)
            ShowToast("The JetKVM isn't sending audio. Turn audio on in the JetKVM's own toolbar or settings.");
        if (_webReady) WebView.Focus();
    }

    private void UpdateAudioUi()
    {
        var on = Device.AudioEnabled;
        AudioToggle.IsChecked = BarAudioToggle.IsChecked = on;
        AudioIcon.Symbol = BarAudioIcon.Symbol = on ? SymbolRegular.Speaker224 : SymbolRegular.SpeakerMute24;
    }

    private void OnReconnectClick(object sender, RoutedEventArgs e) => _ = ConnectAsync();

    // ------------------------------------------------------------------ helpers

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

    private static string? GetClipboardText()
    {
        for (var i = 0; i < 5; i++)
        {
            try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(40); }
        }
        return null;
    }

    private void SetClipboardText(string text)
    {
        for (var i = 0; i < 5; i++)
        {
            try
            {
                Clipboard.SetText(text);
                return;
            }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(40); }
        }
        ShowToast("Couldn't write to the Windows clipboard — another app is holding it.");
    }

    private static void OpenExternal(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)) return;
        try { Process.Start(new ProcessStartInfo(u.ToString()) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Opening external link failed", ex); }
    }
}
