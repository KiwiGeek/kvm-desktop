using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using JetKVM.Desktop.Core;
using JetKVM.Desktop.Native;

namespace JetKVM.Desktop.Views;

public partial class SerialConsoleWindow : Window
{
    private readonly NativeJetKvmSession _session;
    private readonly VtTerminal _terminal = new();
    private readonly string _deviceName;
    private bool _opened;
    private bool _closing;
    private string _terminator = SerialConsole.DefaultTerminator;
    private string _settingsLabel = "Serial console";
    private TerminalPhosphor _phosphor;

    internal SerialConsoleWindow(NativeJetKvmSession session, string deviceName)
    {
        _session = session;
        _deviceName = deviceName;
        InitializeComponent();
        _phosphor = TerminalLook.Parse(AppSettings.Current.TerminalPhosphor);
        TerminalView.Terminal = _terminal;
        TerminalView.Phosphor = _phosphor;
        TerminalView.GridSizeChanged += OnGridSizeChanged;
        TerminalView.Input += OnTerminalInput;
        TerminalView.PasteRequested += PasteClipboard;
        TerminalView.CopyRequested += CopySelection;
        _terminal.Changed += () => TerminalView.InvalidateVisual();
        _session.SerialConsoleOutput += OnOutput;
        _session.SerialConsoleClosed += OnSerialClosed;
        Loaded += OnLoaded;
        Closed += OnClosed;
        ApplyLook();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        TerminalView.FitToSize();
        try
        {
            try
            {
                var settings = await _session.GetSerialSettingsAsync();
                _terminator = SerialConsole.ReadTerminator(settings);
                _settingsLabel = SerialConsole.DescribeSettings(settings);
            }
            catch (Exception ex)
            {
                Log.Info($"Serial settings unavailable: {ex.Message}");
            }
            await _session.OpenSerialConsoleAsync();
            _opened = true;
            _session.ResizeSerialConsole(TerminalView.Rows, TerminalView.Cols);
            StatusText.Text = $"{_deviceName}  ·  {_settingsLabel}  ·  accessory serial";
            TerminalView.Focus();
        }
        catch (Exception ex)
        {
            Log.Info($"Serial console failed to open: {ex.Message}");
            StatusText.Text = ex.Message;
            PowerLamp.Fill = (Brush)FindResource("OfflineBrush") ?? Brushes.IndianRed;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closing = true;
        _session.SerialConsoleOutput -= OnOutput;
        _session.SerialConsoleClosed -= OnSerialClosed;
        _session.CloseSerialConsole();
    }

    private void OnOutput(byte[] data)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing) return;
            _terminal.Feed(data);
        });
    }

    private void OnSerialClosed(string reason)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing) return;
            _opened = false;
            StatusText.Text = string.IsNullOrWhiteSpace(reason) ? "The serial console closed." : reason;
            PowerLamp.Fill = new SolidColorBrush(Color.FromRgb(224, 86, 91));
            if (!string.IsNullOrWhiteSpace(reason))
                _terminal.FeedText($"\r\n[{reason}]\r\n");
        });
    }

    private void OnGridSizeChanged(int rows, int cols)
    {
        if (_opened) _session.ResizeSerialConsole(rows, cols);
        StatusText.Text = $"{_deviceName}  ·  {_settingsLabel}  ·  {cols}×{rows}";
    }

    private void OnTerminalInput(byte[] data)
    {
        if (!_opened) return;
        try
        {
            var text = Encoding.UTF8.GetString(data);
            _session.SendSerialConsoleText(SerialConsole.MapInput(text, _terminator));
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void PasteClipboard()
    {
        if (!_opened) return;
        string? text = null;
        try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); }
        catch (Exception ex) { Log.Info($"Serial paste failed: {ex.Message}"); }
        if (string.IsNullOrEmpty(text)) return;
        try { _session.SendSerialConsoleText(text); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void CopySelection()
    {
        var text = TerminalView.SelectedText();
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); }
        catch (Exception ex) { Log.Info($"Serial copy failed: {ex.Message}"); }
    }

    private void OnColorClick(object sender, RoutedEventArgs e) => SetPhosphor(TerminalPhosphor.Color);
    private void OnAmberClick(object sender, RoutedEventArgs e) => SetPhosphor(TerminalPhosphor.Amber);
    private void OnGreenClick(object sender, RoutedEventArgs e) => SetPhosphor(TerminalPhosphor.Green);

    private void SetPhosphor(TerminalPhosphor phosphor)
    {
        _phosphor = phosphor;
        AppSettings.Update(s => s.TerminalPhosphor = TerminalLook.Persist(phosphor));
        ApplyLook();
        TerminalView.Focus();
    }

    private void ApplyLook()
    {
        TerminalView.Phosphor = _phosphor;
        var bezel = TerminalLook.Bezel(_phosphor);
        var glow = TerminalLook.Foreground(_phosphor);
        Bezel.Background = new SolidColorBrush(bezel);
        Bezel.BorderBrush = new SolidColorBrush(Color.FromRgb(
            (byte)Math.Min(255, bezel.R + 28),
            (byte)Math.Min(255, bezel.G + 22),
            (byte)Math.Min(255, bezel.B + 16)));
        TitleBar.Background = new SolidColorBrush(bezel);
        TitleText.Foreground = new SolidColorBrush(glow);
        SubtitleText.Text = _phosphor switch
        {
            TerminalPhosphor.Amber => "P3 AMBER",
            TerminalPhosphor.Green => "P1 GREEN",
            _ => "ANSI COLOR",
        };
        Highlight(ColorButton, _phosphor == TerminalPhosphor.Color);
        Highlight(AmberButton, _phosphor == TerminalPhosphor.Amber);
        Highlight(GreenButton, _phosphor == TerminalPhosphor.Green);
        TerminalView.InvalidateVisual();
    }

    private static void Highlight(System.Windows.Controls.Button button, bool on)
    {
        button.Background = new SolidColorBrush(on ? Color.FromRgb(90, 70, 42) : Color.FromRgb(42, 33, 24));
        button.BorderBrush = new SolidColorBrush(on ? Color.FromRgb(232, 211, 176) : Color.FromRgb(90, 70, 50));
    }

    private void OnTitleDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        DragMove();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
