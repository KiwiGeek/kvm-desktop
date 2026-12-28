using System.IO;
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
using Wpf.Ui.Controls;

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
    private D3DImage? _d3dImage;
    private nint _gpuSurface;
    private nint _hwnd;
    private int _videoWidth;
    private int _videoHeight;
    private bool _closed;
    private bool _macAudioHintShown;
    private bool _inputReady;
    private bool _mouseCapture;
    private bool _relativeMouse;
    private bool _relativeUiReady;
    private bool _relativeForcedCapture;
    private bool _captureBeforeRelative;
    private bool _haveRelativePos;
    private bool _recenteringRelative;
    private int _relativeX;
    private int _relativeY;
    private byte _buttons;
    private string? _typedPassword;
    private string? _displayOverride;
    private DecodedPicture? _pendingPicture;
    private string _pendingLabel = "";
    private string _videoLabel = "";
    private bool _guestBusy;
    private int _presentPosted;
    private WindowState _restoreState = WindowState.Normal;
    private NativeMethods.RECT? _restoreRect;
    private int _barHoverTicks;
    private int _barAwayTicks;
    private DateTime _barOpenedAt;
    private GuestTerminalWindow? _terminalWindow;
    private SerialConsoleWindow? _serialWindow;
    private readonly DispatcherTimer _lockSyncTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _locksHeld;
    private bool _savedCaps;
    private bool _savedNum;
    private bool _syncingLocalLocks;
    private bool _awaitingLockLed;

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
        UpdateAudioUi();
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
        _lockSyncTimer.Tick += OnLockSyncTimerTick;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Activated += OnActivated;
        Deactivated += OnDeactivated;
        Closed += OnClosed;
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
        DragOver += OnDragOver;
        Drop += OnDrop;
    }

    public Device Device { get; }

    public bool IsFullscreen { get; private set; }

    nint IKeyboardSink.WindowHandle => _hwnd;

    bool IKeyboardSink.OnKey(RawKey key)
    {
        // Our Caps/Num Lock toggles must reach Windows so the local lights change.
        if (KeyboardLockSync.IsOurInjectedLock(key)) return false;
        return !_closed && _forwarder.OnKey(key);
    }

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
        SyncLocalLocksToTarget();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        // The full-screen controls live in a Popup. Moving onto that bar can
        // deactivate this window without the user actually leaving the session.
        if (KeepFullscreenBarOnDeactivate())
            return;
        _forwarder.Reset();
        NativeMethods.ClipCursorNull(0);
        FullscreenBar.IsOpen = false;
        ToastPopup.IsOpen = false;
        ReleasePointer();
        RestoreLocalLocks();
        ApplyLocalCursor();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        RestoreLocalLocks();
        KeyboardHook.Unregister(this);
        NativeMethods.ClipCursorNull(0);
        _barTimer.Stop();
        _clipTimer.Stop();
        _toastTimer.Stop();
        _lockSyncTimer.Stop();
        FullscreenBar.IsOpen = false;
        ToastPopup.IsOpen = false;
        _terminalWindow?.Close();
        _terminalWindow = null;
        _serialWindow?.Close();
        _serialWindow = null;
        _session?.Dispose();
        _session = null;
        Interlocked.Exchange(ref _pendingPicture, null)?.Dispose();
        VideoImage.Source = null;
        _d3dImage = null;
        _gpuSurface = 0;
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
        RestoreLocalLocks();
        _inputReady = false;
        _relativeMouse = false;
        _relativeUiReady = false;
        _relativeForcedCapture = false;
        _haveRelativePos = false;
        _macAudioHintShown = false;
        _terminalWindow?.Close();
        _terminalWindow = null;
        _serialWindow?.Close();
        _serialWindow = null;
        _session?.Dispose();
        _session = new NativeJetKvmSession(Device);
        _session.StatusChanged += s => Dispatcher.BeginInvoke(() => ApplyStatus(s));
        _session.NeedPassword += () => Dispatcher.BeginInvoke(ShowPassword);
        _session.FrameReady += OnFrameReady;
        _session.GuestServicesChanged += () => Dispatcher.BeginInvoke(RefreshServiceStatus);
        _session.OsServicesChanged += () => Dispatcher.BeginInvoke(RefreshServiceStatus);
        _session.KeyboardLedChanged += () => Dispatcher.BeginInvoke(OnKeyboardLedChanged);
        _session.MouseModeChanged += () => Dispatcher.BeginInvoke(ApplyMouseModeUi);
        _session.SetPlaybackEnabled(Device.AudioEnabled);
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
            _relativeUiReady = false;
            ShowError(status.Title, status.Message);
            return;
        }
        if (!_inputReady)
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
        if (picture.Gpu)
        {
            if (!ShowGpuFrame(picture)) return;
        }
        else
        {
            ShowCpuFrame(picture);
        }
        var first = !_inputReady;
        StatusPanel.Visibility = Visibility.Collapsed;
        _inputReady = true;
        _videoLabel = label;
        var shown = ServiceLabel(label);
        if (StatusText.Text != shown) SetStatus("OnlineBrush", shown);
        if (first && IsActive) VideoImage.Focus();
        if (first) MaybeShowMacAudioHint();
        if (first) SyncLocalLocksToTarget();
        if (first) ApplyMouseModeUi();
    }

    private bool ShowGpuFrame(DecodedPicture picture)
    {
        if (picture.Surface == 0) return false;
        if (_d3dImage == null || _videoWidth != picture.Width || _videoHeight != picture.Height || _gpuSurface != picture.Surface)
        {
            _videoWidth = picture.Width;
            _videoHeight = picture.Height;
            _gpuSurface = picture.Surface;
            _bitmap = null;
            _d3dImage ??= new D3DImage();
            VideoImage.Source = _d3dImage;
        }
        _d3dImage.Lock();
        try
        {
            if (!_d3dImage.IsFrontBufferAvailable) return _inputReady;
            _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, picture.Surface, enableSoftwareFallback: true);
            _d3dImage.AddDirtyRect(new Int32Rect(0, 0, picture.Width, picture.Height));
        }
        finally
        {
            _d3dImage.Unlock();
        }
        return true;
    }

    private void ShowCpuFrame(DecodedPicture picture)
    {
        if (picture.Bgra == null) return;
        if (_bitmap == null || _videoWidth != picture.Width || _videoHeight != picture.Height || VideoImage.Source != _bitmap)
        {
            _videoWidth = picture.Width;
            _videoHeight = picture.Height;
            _gpuSurface = 0;
            _d3dImage = null;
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
    }

    private void MaybeShowMacAudioHint()
    {
        if (_macAudioHintShown || !Device.AudioEnabled) return;
        if (!string.Equals(_session?.GuestOs, "macos", StringComparison.OrdinalIgnoreCase)) return;
        _macAudioHintShown = true;
        ShowToast("On the Mac, set Sound output to Playback Inactive. That is the JetKVM USB audio device.");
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
        RestoreLocalLocks();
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
                Dispatcher.BeginInvoke(() =>
                {
                    _relativeForcedCapture = false;
                    SetMouseCapture(!_mouseCapture);
                });
                return true;
            case HostHotkey.SendCtrlAltDel:
                Dispatcher.BeginInvoke(SendCtrlAltDel);
                return true;
            case HostHotkey.ReleaseInput:
                Dispatcher.BeginInvoke(() =>
                {
                    if (_mouseCapture)
                    {
                        _relativeForcedCapture = false;
                        SetMouseCapture(false);
                    }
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

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (!_inputReady || _session == null)
        {
            ShowToast("Connect to the JetKVM before changing its settings.");
            return;
        }
        var dialog = new DeviceSettingsWindow(_session, Device, password =>
        {
            _typedPassword = password;
        })
        { Owner = this };
        dialog.ShowDialog();
        RefreshServiceStatus();
        _ = RefreshMouseModeAsync();
        if (IsActive) VideoImage.Focus();
    }

    private void OnTerminalClick(object sender, RoutedEventArgs e)
    {
        if (!_inputReady || _session == null)
        {
            ShowToast("Connect to the JetKVM before opening the terminal.");
            return;
        }
        if (_session.OsServices?.Connected != true)
        {
            ShowToast("The OS Services terminal needs the target app installed, running, and connected.");
            return;
        }
        if (_session.OsServicesSettings?.TerminalEnabled == false)
        {
            ShowToast("Terminal access is off. Turn it on with the settings button.");
            return;
        }
        if (_terminalWindow != null)
        {
            if (_terminalWindow.WindowState == WindowState.Minimized) _terminalWindow.WindowState = WindowState.Normal;
            _terminalWindow.Activate();
            return;
        }
        _terminalWindow = new GuestTerminalWindow(_session, Device.DisplayName) { Owner = this };
        _terminalWindow.Closed += (_, _) =>
        {
            _terminalWindow = null;
            if (IsActive) VideoImage.Focus();
        };
        _terminalWindow.Show();
    }

    private void OnPowerClick(object sender, RoutedEventArgs e)
    {
        if (!_inputReady || _session == null)
        {
            ShowToast("Connect to the JetKVM before using power controls.");
            return;
        }
        var dialog = new PowerDialog(_session) { Owner = this };
        dialog.ShowDialog();
        if (IsActive) VideoImage.Focus();
    }

    private async void OnSerialClick(object sender, RoutedEventArgs e)
    {
        if (!_inputReady || _session == null)
        {
            ShowToast("Connect to the JetKVM before opening the serial console.");
            return;
        }
        if (_serialWindow != null)
        {
            if (_serialWindow.WindowState == WindowState.Minimized) _serialWindow.WindowState = WindowState.Normal;
            _serialWindow.Activate();
            return;
        }
        try
        {
            var active = await _session.GetActiveExtensionAsync();
            var missing = AccessoryExtension.MissingMessage(AccessoryExtension.Serial, active);
            if (!string.IsNullOrEmpty(missing))
            {
                var prompt = missing + " Turn on Serial Console now?";
                if (!string.IsNullOrEmpty(active))
                    prompt += $" This turns off {AccessoryExtension.Describe(active)}.";
                if (System.Windows.MessageBox.Show(this, prompt, "Serial console", System.Windows.MessageBoxButton.YesNo, MessageBoxImage.Information) != System.Windows.MessageBoxResult.Yes)
                    return;
                await _session.SetActiveExtensionAsync(AccessoryExtension.Serial);
            }
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message);
            return;
        }
        _serialWindow = new SerialConsoleWindow(_session, Device.DisplayName) { Owner = this };
        _serialWindow.Closed += (_, _) =>
        {
            _serialWindow = null;
            if (IsActive) VideoImage.Focus();
        };
        _serialWindow.Show();
    }

    private void OnVirtualMediaClick(object sender, RoutedEventArgs e)
    {
        if (!_inputReady || _session == null)
        {
            ShowToast("Connect to the JetKVM before using virtual media.");
            return;
        }
        var dialog = new VirtualMediaDialog(_session) { Owner = this };
        dialog.ShowDialog();
        if (IsActive) VideoImage.Focus();
    }

    private async void OnPasteClick(object sender, RoutedEventArgs e) => await PasteClipboardAsync();

    private async void OnCopyClick(object sender, RoutedEventArgs e) => await CopyFromTargetAsync();

    private async void OnSendFilesClick(object sender, RoutedEventArgs e)
    {
        if (!_inputReady || _session == null) return;
        if (!_session.GuestFileReceive)
        {
            ShowToast("The target isn't accepting files. Official send is one way, into Downloads. Turn on OS Services and Receive files, and keep the OS Services app running on the target.");
            return;
        }
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = $"Send files to {Device.DisplayName} Downloads" };
        if (dlg.ShowDialog(this) != true || dlg.FileNames.Length == 0) return;
        await SendFilesAsync(dlg.FileNames);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;
        e.Handled = true;
        if (_session?.GuestFileReceive != true)
        {
            ShowToast("The target isn't accepting files. Official send is one way, into Downloads. Turn on OS Services and Receive files, and keep the OS Services app running on the target.");
            return;
        }
        await SendFilesAsync(paths);
    }

    private void OnReceiveFilesClick(object sender, RoutedEventArgs e)
    {
        if (!_inputReady || _session == null)
        {
            ShowToast("Connect to the JetKVM before receiving files.");
            return;
        }
        if (_session.OsServices?.Connected != true)
        {
            ShowToast("Receiving files needs the OS Services app installed, running, and connected.");
            return;
        }
        if (_session.OsServicesSettings?.TerminalEnabled == false)
        {
            ShowToast("Receiving files uses the OS Services terminal. Turn Terminal access on with the settings button.");
            return;
        }
        var dialog = new ReceiveFilesDialog(_session) { Owner = this };
        dialog.ShowDialog();
        if (IsActive) VideoImage.Focus();
    }

    private async Task PasteClipboardAsync()
    {
        if (!_inputReady || _session == null || _guestBusy) return;
        var text = GetClipboardText();
        if (string.IsNullOrEmpty(text))
        {
            ShowToast("Your clipboard has no text to paste.");
            return;
        }
        _guestBusy = true;
        try
        {
            if (!_session.GuestClipboardWrite && text.Length > 200)
                ShowToast($"Typing {text.Length:N0} characters on the target…");
            var mode = await _session.PasteAsync(text);
            ShowToast(mode switch
            {
                "guest" => "Pasted your clipboard on the target.",
                "typed" => "Typed your clipboard on the target.",
                "denied" => "The target refused to accept clipboard text.",
                "empty" => "Your clipboard has no text to paste.",
                _ => "The target did not accept the paste.",
            });
        }
        catch (Exception ex)
        {
            Log.Error("Paste failed", ex);
            ShowToast(ex.Message);
        }
        finally
        {
            _guestBusy = false;
            if (IsActive) VideoImage.Focus();
        }
    }

    private async Task CopyFromTargetAsync()
    {
        if (!_inputReady || _session == null || _guestBusy) return;
        if (!_session.GuestClipboardRead)
        {
            ShowToast("Copying from the target needs OS Services connected and clipboard sharing turned on. Use the settings button in the toolbar.");
            return;
        }
        _guestBusy = true;
        try
        {
            var text = await _session.CopyAsync();
            if (string.IsNullOrEmpty(text))
            {
                ShowToast("The target clipboard is empty.");
                return;
            }
            SetClipboardText(text);
            ShowToast(_session.LastCopyTruncated
                ? "Copied the target clipboard to this PC. The text was truncated."
                : "Copied the target clipboard to this PC.");
        }
        catch (Exception ex)
        {
            Log.Error("Copy from target failed", ex);
            ShowToast(ex.Message);
        }
        finally
        {
            _guestBusy = false;
            if (IsActive) VideoImage.Focus();
        }
    }

    private async Task SendFilesAsync(IReadOnlyList<string> paths)
    {
        if (!_inputReady || _session == null || _guestBusy) return;
        if (!_session.GuestFileReceive)
        {
            ShowToast("The target isn't accepting files. Official send is one way, into Downloads. Turn on OS Services and Receive files, and keep the OS Services app running on the target.");
            return;
        }
        _guestBusy = true;
        try
        {
            var progress = new Progress<string>(ShowToast);
            await _session.SendFilesAsync(paths, progress);
            ShowToast(paths.Count == 1
                ? $"Sent {Path.GetFileName(paths[0])} to the target's Downloads folder."
                : $"Sent {paths.Count} files to the target's Downloads folder.");
        }
        catch (Exception ex)
        {
            Log.Error("Send files failed", ex);
            ShowToast(ex.Message);
        }
        finally
        {
            _guestBusy = false;
            if (IsActive) VideoImage.Focus();
        }
    }

    private void RefreshServiceStatus()
    {
        if (_closed || !_inputReady || string.IsNullOrEmpty(_videoLabel)) return;
        SetStatus("OnlineBrush", ServiceLabel(_videoLabel));
        MaybeShowMacAudioHint();
    }

    private string ServiceLabel(string label) =>
        _session?.OsServices?.Connected == true
            ? (_session.GuestClipboardRead || _session.GuestClipboardWrite ? $"{label} · OS Services" : $"{label} · OS Services, clipboard off")
            : _session?.HasOsServices == true ? $"{label} · OS Services" : label;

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

    private async void OnAudioToggleClick(object sender, RoutedEventArgs e)
    {
        var on = ((ToggleButton)sender).IsChecked == true;
        PersistDevice(d => d.AudioEnabled = on);
        _session?.SetPlaybackEnabled(on);
        UpdateAudioUi();
        if (on && _session != null)
        {
            try
            {
                if (_session.DeviceAudioEnabled != true)
                    await _session.SetDeviceAudioEnabledAsync(true);
            }
            catch (Exception ex)
            {
                Log.Info($"Could not turn JetKVM audio on: {ex.Message}");
            }
            if (_session.DeviceAudioEnabled == false)
                ShowToast("The JetKVM isn't sending audio. Turn audio on in the JetKVM's own toolbar or settings.");
        }
        VideoImage.Focus();
    }

    private void UpdateAudioUi()
    {
        var on = Device.AudioEnabled;
        AudioToggle.IsChecked = BarAudioToggle.IsChecked = on;
        AudioIcon.Symbol = BarAudioIcon.Symbol = on ? SymbolRegular.Speaker224 : SymbolRegular.SpeakerMute24;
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
        ApplyLocalCursor();
        if (IsActive) VideoImage.Focus();
    }

    private void OnFullscreenClick(object sender, RoutedEventArgs e) => SetFullscreen(!IsFullscreen);

    private void OnBarTimerTick(object? sender, EventArgs e)
    {
        var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!IsFullscreen || !NativeMethods.GetCursorPos(out var pt)
            || !NativeMethods.GetMonitorInfo(NativeMethods.MonitorFromWindow(_hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST), ref mi))
        {
            _barHoverTicks = 0;
            return;
        }
        var wr = mi.rcMonitor;
        if (!FullscreenBar.IsOpen)
        {
            if (!IsActive)
            {
                _barHoverTicks = 0;
                return;
            }
            var inZone = InFullscreenBarZone(pt, wr);
            _barHoverTicks = inZone ? _barHoverTicks + 1 : 0;
            if (_barHoverTicks >= 5) OpenBar();
            return;
        }
        var near = IsCursorNearFullscreenBar(pt, wr);
        _barAwayTicks = near ? 0 : _barAwayTicks + 1;
        if (_barAwayTicks >= 8)
        {
            FullscreenBar.IsOpen = false;
            if (_mouseCapture) UpdateClip();
            ApplyLocalCursor();
        }
    }

    private void OpenBar()
    {
        _barHoverTicks = 0;
        _barAwayTicks = 0;
        _barOpenedAt = DateTime.UtcNow;
        FullscreenBar.Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        FullscreenBar.HorizontalOffset = Math.Max(0, (Root.ActualWidth - FullscreenBar.Child.DesiredSize.Width) / 2);
        FullscreenBar.VerticalOffset = 0;
        FullscreenBar.IsOpen = true;
        if (_mouseCapture) UpdateClip();
        ApplyLocalCursor();
    }

    private bool IsCursorNearFullscreenBar(NativeMethods.POINT pt, NativeMethods.RECT monitor)
    {
        if (DateTime.UtcNow - _barOpenedAt < TimeSpan.FromMilliseconds(900))
            return true;
        // Stay open from monitor coordinates. PointToScreen on a Popup is unreliable
        // on displays above the primary monitor, which made the bar vanish as soon
        // as the pointer moved down onto a button.
        if (pt.X >= monitor.Left && pt.X < monitor.Right && pt.Y <= monitor.Top + 80)
            return true;
        if (FullscreenBar.Child is FrameworkElement over && over.IsMouseOver)
            return true;
        var bar = FullscreenBar.Child;
        if (bar is FrameworkElement fe && PresentationSource.FromVisual(fe) != null)
        {
            try
            {
                var tl = fe.PointToScreen(new Point(0, 0));
                var br = fe.PointToScreen(new Point(fe.ActualWidth, fe.ActualHeight));
                if (pt.X >= tl.X - 40 && pt.X <= br.X + 40 && pt.Y <= br.Y + 40 && pt.Y >= tl.Y - 8)
                    return true;
            }
            catch (InvalidOperationException)
            {
            }
        }
        return false;
    }

    private bool KeepFullscreenBarOnDeactivate()
    {
        if (!IsFullscreen || !FullscreenBar.IsOpen) return false;
        var fg = NativeMethods.GetForegroundWindow();
        if (fg == 0) return false;
        NativeMethods.GetWindowThreadProcessId(fg, out var pid);
        if (pid != (uint)Environment.ProcessId) return false;
        return NativeMethods.GetCursorPos(out var pt) && IsCursorNearFullscreenBar(pt, CurrentMonitor());
    }

    private NativeMethods.RECT CurrentMonitor()
    {
        var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (_hwnd != 0 && NativeMethods.GetMonitorInfo(NativeMethods.MonitorFromWindow(_hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST), ref mi))
            return mi.rcMonitor;
        return default;
    }

    private bool InFullscreenBarZone(NativeMethods.POINT pt, NativeMethods.RECT monitor)
    {
        var width = monitor.Right - monitor.Left;
        if (pt.X < monitor.Left + width * 0.2 || pt.X > monitor.Right - width * 0.2) return false;
        if (pt.Y <= monitor.Top + 3) return true;
        // Capture can keep the pointer on the picture, a few pixels below a letterboxed top edge.
        return TryVideoScreenRect(out var video) && pt.Y <= video.Top + 4 && pt.Y <= monitor.Top + 24;
    }

    private void OnBarMouseLeave(object sender, MouseEventArgs e)
    {
        if (NativeMethods.GetCursorPos(out var pt) && IsCursorNearFullscreenBar(pt, CurrentMonitor()))
            return;
        _barAwayTicks = Math.Max(_barAwayTicks, 4);
    }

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
            _haveRelativePos = false;
        }
        ApplyLocalCursor();
        if (IsActive) VideoImage.Focus();
    }

    private void OnMouseToggleClick(object sender, RoutedEventArgs e)
    {
        _relativeForcedCapture = false;
        SetMouseCapture(((ToggleButton)sender).IsChecked == true);
    }

    private void UpdateClip()
    {
        if (!_mouseCapture || !IsActive || !_inputReady || _closed)
        {
            NativeMethods.ClipCursorNull(0);
            return;
        }
        // The full-screen controls sit above the picture. Release the clip so the
        // pointer can move down onto them in both absolute and relative mode.
        if (IsFullscreen && FullscreenBar.IsOpen)
        {
            NativeMethods.ClipCursorNull(0);
            return;
        }
        if (_relativeMouse && !IsFullscreen)
        {
            if (!NativeMethods.GetWindowRect(_hwnd, out var window)) return;
            if (window.Right - window.Left > 8 && window.Bottom - window.Top > 8)
                NativeMethods.ClipCursor(ref window);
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

    private bool CanSyncLocks =>
        !_closed && _inputReady && IsActive && PasswordPanel.Visibility != Visibility.Visible
        && _session?.KeyboardLeds != null;

    private void OnKeyboardLedChanged()
    {
        _awaitingLockLed = false;
        _lockSyncTimer.Stop();
        SyncLocalLocksToTarget();
    }

    private void AwaitTargetLockLed()
    {
        _awaitingLockLed = true;
        _lockSyncTimer.Stop();
        _lockSyncTimer.Start();
    }

    private async void OnLockSyncTimerTick(object? sender, EventArgs e)
    {
        _lockSyncTimer.Stop();
        if (_session == null || _closed) return;
        try { await _session.RefreshKeyboardLedsAsync(); }
        catch (Exception ex) { Log.Info($"Keyboard LED refresh failed: {ex.Message}"); }
        _awaitingLockLed = false;
        SyncLocalLocksToTarget();
    }

    private void SyncLocalLocksToTarget()
    {
        if (!CanSyncLocks || _awaitingLockLed) return;
        var target = _session!.KeyboardLeds!.Value;
        if (!_locksHeld)
        {
            (_savedCaps, _savedNum) = KeyboardLockSync.Read();
            _locksHeld = true;
        }
        var local = KeyboardLockSync.Read();
        var need = KeyboardLockSync.NeedsToggle(local.Caps, local.Num, target.CapsLock, target.NumLock);
        if (!need.Caps && !need.Num) return;
        _syncingLocalLocks = true;
        try { KeyboardLockSync.Apply(target.CapsLock, target.NumLock); }
        finally
        {
            Dispatcher.BeginInvoke(() => _syncingLocalLocks = false, DispatcherPriority.Input);
        }
    }

    private void RestoreLocalLocks()
    {
        _awaitingLockLed = false;
        _lockSyncTimer.Stop();
        if (!_locksHeld) return;
        _syncingLocalLocks = true;
        try { KeyboardLockSync.Apply(_savedCaps, _savedNum); }
        finally
        {
            _locksHeld = false;
            Dispatcher.BeginInvoke(() => _syncingLocalLocks = false, DispatcherPriority.Input);
        }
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
        var hide = CursorToggle.IsChecked == true
            || (_relativeMouse && _mouseCapture && !FullscreenBar.IsOpen);
        VideoImage.Cursor = hide ? Cursors.None : Cursors.Arrow;
        Cursor = FullscreenBar.IsOpen ? Cursors.Arrow : null;
    }

    private void ApplyMouseModeUi()
    {
        if (_closed) return;
        var relative = _session?.RelativeMouse == true;
        var entered = relative && !_relativeMouse;
        var left = !relative && _relativeMouse;
        var readyNow = relative && _inputReady && !_relativeUiReady;
        _relativeMouse = relative;
        _relativeUiReady = relative && _inputReady;
        RelativeMouseToggle.IsChecked = BarRelativeMouseToggle.IsChecked = _relativeMouse;
        if (entered) _haveRelativePos = false;
        if ((entered || readyNow) && _inputReady)
        {
            _captureBeforeRelative = _mouseCapture;
            if (!_mouseCapture)
            {
                _relativeForcedCapture = true;
                SetMouseCapture(true);
            }
            ShowToast("Relative mouse is on. Move to the toolbar or the top edge for controls; Ctrl+Alt+Home releases the mouse.");
        }
        if (left)
        {
            if (_relativeForcedCapture) SetMouseCapture(_captureBeforeRelative);
            _relativeForcedCapture = false;
        }
        ApplyLocalCursor();
        if (_mouseCapture) UpdateClip();
    }

    private async Task RefreshMouseModeAsync()
    {
        if (_session == null || _closed) return;
        try { await _session.RefreshMouseDevicesAsync(); }
        catch (Exception ex) { Log.Info($"Mouse mode refresh failed: {ex.Message}"); }
    }

    private async void OnRelativeMouseToggleClick(object sender, RoutedEventArgs e)
    {
        var want = ((ToggleButton)sender).IsChecked == true;
        RelativeMouseToggle.IsChecked = BarRelativeMouseToggle.IsChecked = want;
        if (_session == null || !_inputReady)
        {
            RelativeMouseToggle.IsChecked = BarRelativeMouseToggle.IsChecked = _relativeMouse;
            ShowToast("Connect to the JetKVM before changing the mouse mode.");
            return;
        }
        var mice = _session.UsbMice;
        var needsUsb = mice != null && (want ? !mice.Relative : !mice.Absolute);
        if (needsUsb && System.Windows.MessageBox.Show(this,
                "The JetKVM needs to turn that USB mouse on. The target will reconnect its USB devices. Continue?",
                "JetKVM", System.Windows.MessageBoxButton.OKCancel, MessageBoxImage.Question) != System.Windows.MessageBoxResult.OK)
        {
            RelativeMouseToggle.IsChecked = BarRelativeMouseToggle.IsChecked = _relativeMouse;
            return;
        }
        try
        {
            await _session.EnsureMouseModeAsync(want);
            ApplyMouseModeUi();
            if (!want)
                ShowToast("Absolute mouse is on. The cursor follows this PC's pointer again.");
        }
        catch (Exception ex)
        {
            Log.Error("Mouse mode change failed", ex);
            ShowToast(ex.Message);
            ApplyMouseModeUi();
        }
        if (IsActive) VideoImage.Focus();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (PasswordPanel.Visibility == Visibility.Visible) return;
        if (TryClipboardChord(e, down: true)) return;
        if (_forwarder.IsForwarding)
        {
            e.Handled = true;
            return;
        }
        // Leave system shortcuts and Alt+F4 on this PC while capture is off, so Close stays possible.
        if (KeysToggle.IsChecked != true && IsLocalSystemShortcut(e)) return;
        var code = HidProtocol.CodeFromKey(e.Key, e.SystemKey);
        if (code == null) return;
        if (_syncingLocalLocks && code is "CapsLock" or "NumLock")
        {
            e.Handled = true;
            return;
        }
        e.Handled = true;
        if (!e.IsRepeat)
        {
            _session?.SendKey(code, press: true);
            if (code is "CapsLock" or "NumLock") AwaitTargetLockLed();
        }
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (PasswordPanel.Visibility == Visibility.Visible) return;
        if (TryClipboardChord(e, down: false)) return;
        if (_forwarder.IsForwarding)
        {
            e.Handled = true;
            return;
        }
        if (KeysToggle.IsChecked != true && IsLocalSystemShortcut(e)) return;
        var code = HidProtocol.CodeFromKey(e.Key, e.SystemKey);
        if (code == null) return;
        if (_syncingLocalLocks && code is "CapsLock" or "NumLock")
        {
            e.Handled = true;
            return;
        }
        e.Handled = true;
        _session?.SendKey(code, press: false);
    }

    private bool TryClipboardChord(KeyEventArgs e, bool down)
    {
        if (!_inputReady) return false;
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
            || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            return false;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.V)
        {
            e.Handled = true;
            if (down && !e.IsRepeat) _ = PasteClipboardAsync();
            return true;
        }
        if (key == Key.C && _session?.GuestClipboardRead == true)
        {
            e.Handled = true;
            if (down && !e.IsRepeat) _ = CopyFromTargetAsync();
            return true;
        }
        return false;
    }

    private static bool IsLocalSystemShortcut(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LWin or Key.RWin or Key.Snapshot or Key.PrintScreen) return true;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && key is Key.Tab or Key.Escape or Key.Space or Key.F4) return true;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && key == Key.Escape) return true;
        return false;
    }

    private void OnVideoMouseEnter(object sender, MouseEventArgs e)
    {
        _haveRelativePos = false;
        ApplyLocalCursor();
    }

    private void OnVideoMouseMove(object sender, MouseEventArgs e)
    {
        if (_relativeMouse) SendRelativeMouse(e);
        else SendMouse(e);
    }

    private void OnVideoMouseDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        VideoImage.Focus();
        VideoImage.CaptureMouse();
        if (_relativeMouse) SendRelativeMouse(e);
        else SendMouse(e);
    }

    private void OnVideoMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_relativeMouse) SendRelativeMouse(e);
        else SendMouse(e);
        if (e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released
            && e.MiddleButton == MouseButtonState.Released)
            VideoImage.ReleaseMouseCapture();
    }

    private void OnVideoMouseLeave(object sender, MouseEventArgs e)
    {
        _haveRelativePos = false;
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
        if (FullscreenBar.IsOpen) return;
        var pos = e.GetPosition(VideoImage);
        MapToHid(pos, out var x, out var y);
        _session.SendPointer(x, y, ReadButtons(e));
    }

    private void SendRelativeMouse(MouseEventArgs e)
    {
        if (_session == null || !_inputReady) return;
        if (FullscreenBar.IsOpen) return;
        if (_recenteringRelative)
        {
            _recenteringRelative = false;
            RememberRelativePos();
            return;
        }
        if (!NativeMethods.GetCursorPos(out var pt)) return;
        var buttons = ReadButtons(e);
        if (!_haveRelativePos)
        {
            _relativeX = pt.X;
            _relativeY = pt.Y;
            _haveRelativePos = true;
            _session.SendRelativeMouse(0, 0, buttons);
            return;
        }
        var dx = pt.X - _relativeX;
        var dy = pt.Y - _relativeY;
        _relativeX = pt.X;
        _relativeY = pt.Y;
        if (dx != 0 || dy != 0 || buttons != _buttons)
            _session.SendRelativeMouse(dx, dy, buttons);
        RecenterRelativeCursorIfNeeded(pt);
    }

    private byte ReadButtons(MouseEventArgs e)
    {
        _buttons = 0;
        if (e.LeftButton == MouseButtonState.Pressed) _buttons |= 1;
        if (e.RightButton == MouseButtonState.Pressed) _buttons |= 2;
        if (e.MiddleButton == MouseButtonState.Pressed) _buttons |= 4;
        return _buttons;
    }

    private void RememberRelativePos()
    {
        if (!NativeMethods.GetCursorPos(out var pt)) return;
        _relativeX = pt.X;
        _relativeY = pt.Y;
        _haveRelativePos = true;
    }

    private void RecenterRelativeCursorIfNeeded(NativeMethods.POINT pt)
    {
        if (!_mouseCapture || FullscreenBar.IsOpen) return;
        if (!TryVideoScreenRect(out var rect)) return;
        // Once the pointer has left the picture for the toolbar or title bar, leave it there.
        if (pt.X < rect.Left || pt.X >= rect.Right || pt.Y < rect.Top || pt.Y >= rect.Bottom)
            return;
        const int margin = 24;
        var nearLeft = pt.X <= rect.Left + margin;
        var nearRight = pt.X >= rect.Right - margin;
        var nearTop = pt.Y <= rect.Top + margin;
        var nearBottom = pt.Y >= rect.Bottom - margin;
        if (!nearLeft && !nearRight && !nearTop && !nearBottom) return;
        // Windowed: the top edge is the way back to the toolbar. Full screen: the top
        // centre is the hover zone that opens the control bar.
        if (nearTop && !IsFullscreen) return;
        if (IsFullscreen && nearTop)
        {
            var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (NativeMethods.GetMonitorInfo(NativeMethods.MonitorFromWindow(_hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST), ref mi)
                && InFullscreenBarZone(pt, mi.rcMonitor))
                return;
        }
        var cx = (rect.Left + rect.Right) / 2;
        var cy = (rect.Top + rect.Bottom) / 2;
        _recenteringRelative = true;
        NativeMethods.SetCursorPos(cx, cy);
        _relativeX = cx;
        _relativeY = cy;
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
