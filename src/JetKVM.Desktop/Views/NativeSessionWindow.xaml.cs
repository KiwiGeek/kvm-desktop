using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using JetKVM.Desktop.Core;
using JetKVM.Desktop.Native;

namespace JetKVM.Desktop.Views;

/// <summary>
/// Spike native session: always windowed, with a visible Close button, title-bar close, and Alt+F4.
/// Keyboard shortcuts are not captured, so closing the app stays possible.
/// </summary>
public partial class NativeSessionWindow : Window
{
    private NativeJetKvmSession? _session;
    private WriteableBitmap? _bitmap;
    private int _videoWidth;
    private int _videoHeight;
    private bool _closed;
    private byte _buttons;
    private string? _typedPassword;
    private DecodedPicture? _pendingPicture;
    private string _pendingLabel = "";
    private int _presentPosted;

    public NativeSessionWindow(Device device)
    {
        InitializeComponent();
        Device = device;
        Title = $"{device.DisplayName} — JetKVM";
        DeviceNameText.Text = device.DisplayName;
        StatusText.Text = "Native client spike";
        Loaded += async (_, _) =>
        {
            Focus();
            await ConnectAsync();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _session?.Dispose();
            _session = null;
            Interlocked.Exchange(ref _pendingPicture, null)?.Dispose();
        };
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
    }

    public Device Device { get; }

    private async Task ConnectAsync()
    {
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
            ShowError(status.Title, status.Message);
            return;
        }
        if (_bitmap == null)
            ShowBusy(status.Title, status.Message);
        else
            StatusText.Text = status.Message;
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
                    System.Runtime.InteropServices.Marshal.Copy(picture.Bgra, 0, (nint)dest, picture.ByteCount);
                }
                else
                {
                    for (var y = 0; y < picture.Height; y++)
                        System.Runtime.InteropServices.Marshal.Copy(picture.Bgra, y * srcStride, (nint)(dest + y * destStride), srcStride);
                }
            }
            _bitmap.AddDirtyRect(new Int32Rect(0, 0, picture.Width, picture.Height));
        }
        finally
        {
            _bitmap.Unlock();
        }
        StatusPanel.Visibility = Visibility.Collapsed;
        if (StatusText.Text != label) StatusText.Text = label;
    }

    private void ShowBusy(string title, string message)
    {
        StatusPanel.Visibility = Visibility.Visible;
        Spinner.Visibility = Visibility.Visible;
        PanelTitle.Text = title;
        PanelMessage.Text = message;
        PasswordPanel.Visibility = Visibility.Collapsed;
        PanelButtons.Visibility = Visibility.Collapsed;
        StatusText.Text = message;
    }

    private void ShowError(string title, string message)
    {
        StatusPanel.Visibility = Visibility.Visible;
        Spinner.Visibility = Visibility.Collapsed;
        PanelTitle.Text = title;
        PanelMessage.Text = message;
        PasswordPanel.Visibility = Visibility.Collapsed;
        PanelButtons.Visibility = Visibility.Visible;
        StatusText.Text = title;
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
        PasswordInput.Focus();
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

    private async void OnReconnectClick(object sender, RoutedEventArgs e) => await ConnectAsync();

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

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (PasswordPanel.Visibility == Visibility.Visible) return;
        // Leave Alt+F4 and the title bar alone so the spike can always be closed.
        if (e.Key == Key.F4 && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return;
        if (e.Key == Key.System && e.SystemKey == Key.F4) return;
        var code = HidProtocol.CodeFromKey(e.Key, e.SystemKey);
        if (code == null) return;
        e.Handled = true;
        if (!e.IsRepeat) _session?.SendKey(code, press: true);
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (PasswordPanel.Visibility == Visibility.Visible) return;
        if (e.Key == Key.F4 && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return;
        var code = HidProtocol.CodeFromKey(e.Key, e.SystemKey);
        if (code == null) return;
        e.Handled = true;
        _session?.SendKey(code, press: false);
    }

    private void OnVideoMouseMove(object sender, MouseEventArgs e) => SendMouse(e);

    private void OnVideoMouseDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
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
        {
            _buttons = 0;
            _session?.ReleaseButtons();
        }
    }

    private void OnVideoMouseWheel(object sender, MouseWheelEventArgs e)
    {
        _session?.SendWheel(e.Delta, 0);
        e.Handled = true;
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
        var viewW = VideoImage.ActualWidth;
        var viewH = VideoImage.ActualHeight;
        var streamAspect = _videoWidth / (double)_videoHeight;
        var viewAspect = viewW / viewH;
        double effectiveW = viewW, effectiveH = viewH, offsetX = 0, offsetY = 0;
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
        var clampedX = Math.Min(Math.Max(offsetX, pos.X), offsetX + effectiveW);
        var clampedY = Math.Min(Math.Max(offsetY, pos.Y), offsetY + effectiveH);
        x = (int)Math.Round((clampedX - offsetX) / effectiveW * 32767);
        y = (int)Math.Round((clampedY - offsetY) / effectiveH * 32767);
    }
}
