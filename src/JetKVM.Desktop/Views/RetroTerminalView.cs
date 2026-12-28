using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using JetKVM.Desktop.Native;

namespace JetKVM.Desktop.Views;

/// <summary>Draws a VT screen as a CRT: cell grid, phosphor glow, scanlines, and a vignette.</summary>
internal sealed class RetroTerminalView : FrameworkElement
{
    private static readonly FontFamily TerminalFont = new("Cascadia Mono, Consolas, Courier New");
    private readonly DispatcherTimer _blink = new() { Interval = TimeSpan.FromMilliseconds(530) };
    private readonly Typeface _regular = new(TerminalFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private readonly Typeface _bold = new(TerminalFont, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private VtTerminal? _terminal;
    private TerminalPhosphor _phosphor = TerminalPhosphor.Color;
    private double _cellWidth = 9;
    private double _cellHeight = 18;
    private double _fontSize = 16;
    private bool _cursorOn = true;
    private bool _selecting;
    private int _selStartCol;
    private int _selStartRow;
    private int _selEndCol;
    private int _selEndRow;
    private GlyphTypeface? _regularGlyphs;
    private GlyphTypeface? _boldGlyphs;

    public RetroTerminalView()
    {
        Focusable = true;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        _blink.Tick += (_, _) =>
        {
            _cursorOn = !_cursorOn;
            InvalidateVisual();
        };
        Loaded += (_, _) =>
        {
            MeasureCells();
            _blink.Start();
            Focus();
        };
        Unloaded += (_, _) => _blink.Stop();
        SizeChanged += (_, _) =>
        {
            MeasureCells();
            FitToSize();
        };
    }

    public event Action<int, int>? GridSizeChanged;
    public event Action<byte[]>? Input;
    public event Action? PasteRequested;
    public event Action? CopyRequested;

    public VtTerminal Terminal
    {
        get => _terminal ?? throw new InvalidOperationException("The terminal is not attached.");
        set
        {
            _terminal = value;
            InvalidateVisual();
        }
    }

    public TerminalPhosphor Phosphor
    {
        get => _phosphor;
        set
        {
            _phosphor = value;
            InvalidateVisual();
        }
    }

    public int Cols { get; private set; } = 80;
    public int Rows { get; private set; } = 24;

    public string SelectedText()
    {
        if (_terminal == null || !HasSelection) return "";
        NormalizeSelection(out var c1, out var r1, out var c2, out var r2);
        var lines = new List<string>();
        for (var row = r1; row <= r2; row++)
        {
            var start = row == r1 ? c1 : 0;
            var end = row == r2 ? c2 : Cols - 1;
            var chars = new char[Math.Max(0, end - start + 1)];
            for (var col = start; col <= end; col++)
            {
                var cell = _terminal.CellAt(col, row);
                chars[col - start] = cell.Codepoint is > 0 and <= 0xFFFF ? (char)cell.Codepoint : ' ';
            }
            lines.Add(new string(chars).TrimEnd());
        }
        return string.Join(Environment.NewLine, lines);
    }

    public void FitToSize()
    {
        if (ActualWidth < 8 || ActualHeight < 8) return;
        MeasureCells();
        var cols = Math.Max(20, (int)(ActualWidth / _cellWidth));
        var rows = Math.Max(8, (int)(ActualHeight / _cellHeight));
        if (cols == Cols && rows == Rows) return;
        Cols = cols;
        Rows = rows;
        _terminal?.Resize(cols, rows);
        GridSizeChanged?.Invoke(rows, cols);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var background = TerminalLook.Background(_phosphor);
        dc.DrawRectangle(new SolidColorBrush(background), null, new Rect(RenderSize));
        if (_terminal == null) return;

        var glow = new SolidColorBrush(TerminalLook.Glow(_phosphor));
        var originX = Math.Max(0, (ActualWidth - Cols * _cellWidth) / 2);
        var originY = Math.Max(0, (ActualHeight - Rows * _cellHeight) / 2);

        for (var row = 0; row < Rows; row++)
        {
            for (var col = 0; col < Cols; col++)
            {
                var cell = _terminal.CellAt(col, row);
                var selected = IsSelected(col, row);
                var inverse = cell.Attr.HasFlag(TermAttr.Inverse) ^ selected;
                var fg = TerminalLook.Resolve(_phosphor, inverse ? cell.Bg : cell.Fg, foreground: true,
                    cell.Attr.HasFlag(TermAttr.Bold), cell.Attr.HasFlag(TermAttr.Dim));
                var bg = TerminalLook.Resolve(_phosphor, inverse ? cell.Fg : cell.Bg, foreground: false,
                    bold: false, dim: false);
                if (!inverse && cell.Bg == 0) bg = background;
                if (inverse && cell.Fg == 0 && cell.Bg == 0)
                {
                    bg = TerminalLook.Foreground(_phosphor);
                    fg = background;
                }

                var x = originX + col * _cellWidth;
                var y = originY + row * _cellHeight;
                if (bg != background || inverse)
                    dc.DrawRectangle(new SolidColorBrush(bg), null, new Rect(x, y, _cellWidth, _cellHeight));

                if (cell.Attr.HasFlag(TermAttr.Hidden) || cell.Codepoint is 0 or ' ') continue;
                var text = char.ConvertFromUtf32(cell.Codepoint);
                if (_phosphor != TerminalPhosphor.Color)
                    DrawGlyph(dc, text, x + 0.6, y + 0.4, glow, cell.Attr.HasFlag(TermAttr.Bold));
                DrawGlyph(dc, text, x, y, new SolidColorBrush(fg), cell.Attr.HasFlag(TermAttr.Bold));
                if (cell.Attr.HasFlag(TermAttr.Underline))
                {
                    var pen = new Pen(new SolidColorBrush(fg), 1);
                    dc.DrawLine(pen, new Point(x, y + _cellHeight - 2), new Point(x + _cellWidth, y + _cellHeight - 2));
                }
            }
        }

        if (_terminal.CursorVisible && _terminal.ScrollOffset == 0 && _cursorOn && IsKeyboardFocusWithin)
        {
            var cx = originX + _terminal.CursorX * _cellWidth;
            var cy = originY + _terminal.CursorY * _cellHeight;
            var cursor = new SolidColorBrush(Color.FromArgb(180, TerminalLook.Cursor(_phosphor).R, TerminalLook.Cursor(_phosphor).G, TerminalLook.Cursor(_phosphor).B));
            dc.DrawRectangle(cursor, null, new Rect(cx, cy, _cellWidth, _cellHeight));
        }

        DrawScanlines(dc);
        DrawVignette(dc);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        _terminal?.Scroll(e.Delta > 0 ? 3 : -3);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        var (col, row) = Hit(e.GetPosition(this));
        _selecting = true;
        _selStartCol = _selEndCol = col;
        _selStartRow = _selEndRow = row;
        CaptureMouse();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_selecting) return;
        var (col, row) = Hit(e.GetPosition(this));
        _selEndCol = col;
        _selEndRow = row;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_selecting) return;
        _selecting = false;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.C)
        {
            CopyRequested?.Invoke();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.V
            || Keyboard.Modifiers == ModifierKeys.Control && key == Key.V
            || Keyboard.Modifiers == ModifierKeys.Shift && key == Key.Insert)
        {
            PasteRequested?.Invoke();
            e.Handled = true;
            return;
        }

        var encoded = TerminalKeys.FromKey(key, Keyboard.Modifiers, _terminal?.ApplicationCursorKeys == true);
        if (encoded != null)
        {
            _terminal?.FollowOutput();
            Input?.Invoke(encoded);
            e.Handled = true;
        }
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text)) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        _terminal?.FollowOutput();
        Input?.Invoke(TerminalKeys.FromText(e.Text, Keyboard.Modifiers));
        e.Handled = true;
    }

    private bool HasSelection => _selStartCol != _selEndCol || _selStartRow != _selEndRow;

    private void MeasureCells()
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var sample = new FormattedText("M", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            _regular, _fontSize, Brushes.White, dpi);
        _cellWidth = Math.Max(7, sample.WidthIncludingTrailingWhitespace);
        _cellHeight = Math.Max(12, sample.Height + 2);
        _regular.TryGetGlyphTypeface(out _regularGlyphs);
        _bold.TryGetGlyphTypeface(out _boldGlyphs);
    }

    private void DrawGlyph(DrawingContext dc, string text, double x, double y, Brush brush, bool bold)
    {
        var glyphs = bold ? _boldGlyphs ?? _regularGlyphs : _regularGlyphs;
        if (glyphs == null || text.Length == 0)
        {
            var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                bold ? _bold : _regular, _fontSize, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(formatted, new Point(x, y));
            return;
        }

        var indices = new ushort[text.Length];
        var widths = new double[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (!glyphs.CharacterToGlyphMap.TryGetValue(ch, out var glyph))
                glyphs.CharacterToGlyphMap.TryGetValue('?', out glyph);
            indices[i] = glyph;
            widths[i] = _cellWidth;
        }
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var run = new GlyphRun(glyphs, 0, false, _fontSize, (float)dpi, indices, new Point(x, y + _fontSize),
            widths, null, null, null, null, null, null);
        dc.DrawGlyphRun(brush, run);
    }

    private void DrawScanlines(DrawingContext dc)
    {
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(_phosphor == TerminalPhosphor.Color ? (byte)28 : (byte)48, 0, 0, 0)), 1);
        for (var y = 0.5; y < ActualHeight; y += 3)
            dc.DrawLine(pen, new Point(0, y), new Point(ActualWidth, y));
    }

    private void DrawVignette(DrawingContext dc)
    {
        var brush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.5),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.75,
            RadiusY = 0.75,
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.55));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(110, 0, 0, 0), 1));
        dc.DrawRectangle(brush, null, new Rect(RenderSize));
    }

    private (int Col, int Row) Hit(Point point)
    {
        var originX = Math.Max(0, (ActualWidth - Cols * _cellWidth) / 2);
        var originY = Math.Max(0, (ActualHeight - Rows * _cellHeight) / 2);
        var col = (int)Math.Clamp((point.X - originX) / _cellWidth, 0, Cols - 1);
        var row = (int)Math.Clamp((point.Y - originY) / _cellHeight, 0, Rows - 1);
        return (col, row);
    }

    private bool IsSelected(int col, int row)
    {
        if (!HasSelection) return false;
        NormalizeSelection(out var c1, out var r1, out var c2, out var r2);
        if (row < r1 || row > r2) return false;
        if (row == r1 && row == r2) return col >= c1 && col <= c2;
        if (row == r1) return col >= c1;
        if (row == r2) return col <= c2;
        return true;
    }

    private void NormalizeSelection(out int c1, out int r1, out int c2, out int r2)
    {
        if (_selStartRow < _selEndRow || _selStartRow == _selEndRow && _selStartCol <= _selEndCol)
        {
            c1 = _selStartCol; r1 = _selStartRow; c2 = _selEndCol; r2 = _selEndRow;
        }
        else
        {
            c1 = _selEndCol; r1 = _selEndRow; c2 = _selStartCol; r2 = _selStartRow;
        }
    }
}
