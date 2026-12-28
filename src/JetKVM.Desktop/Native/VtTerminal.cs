using System.Text;

namespace JetKVM.Desktop.Native;

[Flags]
internal enum TermAttr : byte
{
    None = 0,
    Bold = 1,
    Dim = 2,
    Italic = 4,
    Underline = 8,
    Inverse = 16,
    Hidden = 32,
}

internal struct TermCell
{
    public int Codepoint;
    public uint Fg;
    public uint Bg;
    public TermAttr Attr;

    public static TermCell Blank => new() { Codepoint = ' ' };
}

/// <summary>
/// A compact xterm-256color screen: UTF-8, CSI cursor/erase/SGR, scroll regions,
/// alternate screen, and a scrollback buffer. Enough for a login shell and common TUIs.
/// </summary>
internal sealed class VtTerminal
{
    private const int MaxScrollback = 2000;
    private TermCell[][] _screen;
    private TermCell[][] _savedScreen;
    private readonly List<TermCell[]> _scrollback = [];
    private readonly List<int> _params = [];
    private readonly StringBuilder _csi = new();
    private readonly StringBuilder _osc = new();
    private readonly byte[] _utf8 = new byte[4];
    private int _utf8Len;
    private int _utf8Need;
    private ParserState _state;
    private bool _csiPrivate;
    private int _savedX;
    private int _savedY;
    private TermCell _pen = TermCell.Blank;
    private int _scrollTop;
    private int _scrollBottom;
    private bool _wrapPending;
    private bool _originMode;
    private bool _onAlt;
    private int _savedPrimaryX;
    private int _savedPrimaryY;

    public VtTerminal(int cols = 80, int rows = 24)
    {
        Cols = Math.Max(2, cols);
        Rows = Math.Max(2, rows);
        _screen = CreateScreen(Cols, Rows);
        _savedScreen = CreateScreen(Cols, Rows);
        _scrollBottom = Rows - 1;
        CursorVisible = true;
    }

    public event Action? Changed;
    public event Action? Bell;

    public int Cols { get; private set; }
    public int Rows { get; private set; }
    public int CursorX { get; private set; }
    public int CursorY { get; private set; }
    public bool CursorVisible { get; private set; }
    public bool ApplicationCursorKeys { get; private set; }
    public bool BracketedPaste { get; private set; }
    public string Title { get; private set; } = "";
    public int ScrollOffset { get; private set; }
    public int ScrollbackCount => _scrollback.Count;

    public TermCell CellAt(int col, int row)
    {
        col = Math.Clamp(col, 0, Cols - 1);
        row = Math.Clamp(row, 0, Rows - 1);
        if (ScrollOffset <= 0) return _screen[row][col];
        var index = _scrollback.Count - ScrollOffset + row;
        if (index < 0) return TermCell.Blank;
        if (index < _scrollback.Count)
        {
            var line = _scrollback[index];
            return col < line.Length ? line[col] : TermCell.Blank;
        }
        var screenRow = index - _scrollback.Count;
        return screenRow < Rows ? _screen[screenRow][col] : TermCell.Blank;
    }

    public void Resize(int cols, int rows)
    {
        cols = Math.Clamp(cols, 2, 512);
        rows = Math.Clamp(rows, 2, 256);
        if (cols == Cols && rows == Rows) return;
        _screen = ResizeScreen(_screen, Cols, Rows, cols, rows);
        _savedScreen = ResizeScreen(_savedScreen, Cols, Rows, cols, rows);
        Cols = cols;
        Rows = rows;
        _scrollTop = 0;
        _scrollBottom = Rows - 1;
        CursorX = Math.Clamp(CursorX, 0, Cols - 1);
        CursorY = Math.Clamp(CursorY, 0, Rows - 1);
        _wrapPending = false;
        ScrollOffset = 0;
        Changed?.Invoke();
    }

    public void Scroll(int delta)
    {
        if (_onAlt) return;
        ScrollOffset = Math.Clamp(ScrollOffset + delta, 0, _scrollback.Count);
        Changed?.Invoke();
    }

    public void FollowOutput()
    {
        if (ScrollOffset == 0) return;
        ScrollOffset = 0;
        Changed?.Invoke();
    }

    public void Feed(ReadOnlySpan<byte> data)
    {
        foreach (var b in data) FeedByte(b);
        Changed?.Invoke();
    }

    public void FeedText(string text) => Feed(Encoding.UTF8.GetBytes(text));

    private void FeedByte(byte b)
    {
        if (_utf8Need > 0)
        {
            if ((b & 0xC0) == 0x80 && _utf8Len < _utf8.Length)
            {
                _utf8[_utf8Len++] = b;
                if (_utf8Len == _utf8Need)
                {
                    var rune = DecodeUtf8(_utf8.AsSpan(0, _utf8Need));
                    _utf8Need = 0;
                    _utf8Len = 0;
                    PutCodepoint(rune);
                }
                return;
            }
            _utf8Need = 0;
            _utf8Len = 0;
            PutCodepoint(0xFFFD);
        }

        switch (_state)
        {
            case ParserState.Ground:
                Ground(b);
                break;
            case ParserState.Escape:
                Escape(b);
                break;
            case ParserState.Csi:
                Csi(b);
                break;
            case ParserState.Osc:
                Osc(b);
                break;
            case ParserState.OscEscape:
                _state = b == (byte)'\\' ? ParserState.Ground : ParserState.Osc;
                if (_state == ParserState.Ground) FinishOsc();
                break;
            case ParserState.Charset:
                _state = ParserState.Ground;
                break;
            case ParserState.Skip:
                if (b == 0x07) _state = ParserState.Ground;
                else if (b == 0x1B) _state = ParserState.SkipEscape;
                break;
            case ParserState.SkipEscape:
                _state = b == (byte)'\\' ? ParserState.Ground : ParserState.Skip;
                break;
        }
    }

    private void Ground(byte b)
    {
        if (b == 0x1B)
        {
            _state = ParserState.Escape;
            return;
        }
        if (b < 0x20)
        {
            Control(b);
            return;
        }
        if (b < 0x80)
        {
            PutCodepoint(b);
            return;
        }
        if ((b & 0xE0) == 0xC0) StartUtf8(b, 2);
        else if ((b & 0xF0) == 0xE0) StartUtf8(b, 3);
        else if ((b & 0xF8) == 0xF0) StartUtf8(b, 4);
        else PutCodepoint(0xFFFD);
    }

    private void StartUtf8(byte b, int need)
    {
        _utf8[0] = b;
        _utf8Len = 1;
        _utf8Need = need;
    }

    private void Control(byte b)
    {
        switch (b)
        {
            case 0x07:
                Bell?.Invoke();
                break;
            case 0x08:
                _wrapPending = false;
                if (CursorX > 0) CursorX--;
                break;
            case 0x09:
                _wrapPending = false;
                CursorX = Math.Min(Cols - 1, (CursorX + 8) & ~7);
                break;
            case 0x0A:
            case 0x0B:
            case 0x0C:
                LineFeed();
                break;
            case 0x0D:
                _wrapPending = false;
                CursorX = 0;
                break;
        }
    }

    private void Escape(byte b)
    {
        _state = ParserState.Ground;
        switch (b)
        {
            case (byte)'[':
                _csi.Clear();
                _params.Clear();
                _csiPrivate = false;
                _state = ParserState.Csi;
                break;
            case (byte)']':
                _osc.Clear();
                _state = ParserState.Osc;
                break;
            case (byte)'P':
            case (byte)'X':
            case (byte)'^':
            case (byte)'_':
                _state = ParserState.Skip;
                break;
            case (byte)'(':
            case (byte)')':
            case (byte)'*':
            case (byte)'+':
                _state = ParserState.Charset;
                break;
            case (byte)'7':
                SaveCursor();
                break;
            case (byte)'8':
                RestoreCursor();
                break;
            case (byte)'c':
                Reset();
                break;
            case (byte)'D':
                LineFeed();
                break;
            case (byte)'E':
                CursorX = 0;
                LineFeed();
                break;
            case (byte)'M':
                ReverseIndex();
                break;
        }
    }

    private void Csi(byte b)
    {
        if (b == '?' && _csi.Length == 0)
        {
            _csiPrivate = true;
            return;
        }
        if (b is >= (byte)'0' and <= (byte)'9' or (byte)';' or (byte)':')
        {
            if (_csi.Length < 64) _csi.Append((char)b);
            return;
        }
        ParseParams();
        _state = ParserState.Ground;
        DispatchCsi((char)b);
    }

    private void Osc(byte b)
    {
        if (b == 0x07)
        {
            _state = ParserState.Ground;
            FinishOsc();
            return;
        }
        if (b == 0x1B)
        {
            _state = ParserState.OscEscape;
            return;
        }
        if (_osc.Length < 256) _osc.Append((char)b);
    }

    private void FinishOsc()
    {
        var text = _osc.ToString();
        var split = text.IndexOf(';');
        if (split <= 0) return;
        if (text[..split] is "0" or "2")
            Title = text[(split + 1)..];
    }

    private void ParseParams()
    {
        _params.Clear();
        if (_csi.Length == 0)
        {
            _params.Add(0);
            return;
        }
        var current = 0;
        var any = false;
        foreach (var ch in _csi.ToString())
        {
            if (ch is ';' or ':')
            {
                _params.Add(any ? current : 0);
                current = 0;
                any = false;
            }
            else
            {
                current = current * 10 + (ch - '0');
                any = true;
            }
        }
        _params.Add(any ? current : 0);
    }

    private int P(int index, int fallback = 1)
    {
        if (index >= _params.Count) return fallback;
        return _params[index] == 0 ? fallback : _params[index];
    }

    private void DispatchCsi(char cmd)
    {
        _wrapPending = false;
        if (_csiPrivate)
        {
            DispatchPrivate(cmd);
            return;
        }
        switch (cmd)
        {
            case 'A': CursorY = Math.Max(Top(), CursorY - P(0)); break;
            case 'B': CursorY = Math.Min(Bottom(), CursorY + P(0)); break;
            case 'C': CursorX = Math.Min(Cols - 1, CursorX + P(0)); break;
            case 'D': CursorX = Math.Max(0, CursorX - P(0)); break;
            case 'E': CursorX = 0; CursorY = Math.Min(Bottom(), CursorY + P(0)); break;
            case 'F': CursorX = 0; CursorY = Math.Max(Top(), CursorY - P(0)); break;
            case 'G':
            case '`': CursorX = Math.Clamp(P(0) - 1, 0, Cols - 1); break;
            case 'd': CursorY = Math.Clamp((_originMode ? Top() : 0) + P(0) - 1, 0, Rows - 1); break;
            case 'H':
            case 'f':
                CursorY = Math.Clamp((_originMode ? Top() : 0) + P(0) - 1, 0, Rows - 1);
                CursorX = Math.Clamp(P(1) - 1, 0, Cols - 1);
                break;
            case 'J': EraseDisplay(P(0, 0)); break;
            case 'K': EraseLine(P(0, 0)); break;
            case 'm': ApplySgr(); break;
            case 'r':
                _scrollTop = Math.Clamp(P(0) - 1, 0, Rows - 1);
                _scrollBottom = Math.Clamp(P(1, Rows) - 1, 0, Rows - 1);
                if (_scrollBottom < _scrollTop) (_scrollTop, _scrollBottom) = (0, Rows - 1);
                CursorX = 0;
                CursorY = _originMode ? _scrollTop : 0;
                break;
            case 's': SaveCursor(); break;
            case 'u': RestoreCursor(); break;
            case 'S': ScrollUp(P(0)); break;
            case 'T': ScrollDown(P(0)); break;
            case 'L': InsertLines(P(0)); break;
            case 'M': DeleteLines(P(0)); break;
            case '@': InsertChars(P(0)); break;
            case 'P': DeleteChars(P(0)); break;
            case 'X': EraseChars(P(0)); break;
            case 'n':
                break;
        }
    }

    private void DispatchPrivate(char cmd)
    {
        var set = cmd == 'h';
        if (cmd is not ('h' or 'l')) return;
        foreach (var mode in _params)
        {
            switch (mode)
            {
                case 1:
                    ApplicationCursorKeys = set;
                    break;
                case 6:
                    _originMode = set;
                    CursorX = 0;
                    CursorY = set ? _scrollTop : 0;
                    break;
                case 7:
                    break;
                case 25:
                    CursorVisible = set;
                    break;
                case 47:
                case 1047:
                case 1049:
                    SetAltScreen(set, saveCursor: mode == 1049);
                    break;
                case 2004:
                    BracketedPaste = set;
                    break;
            }
        }
    }

    private void ApplySgr()
    {
        if (_params.Count == 0) _params.Add(0);
        for (var i = 0; i < _params.Count; i++)
        {
            var n = _params[i];
            switch (n)
            {
                case 0:
                    _pen = TermCell.Blank;
                    break;
                case 1: _pen.Attr |= TermAttr.Bold; break;
                case 2: _pen.Attr |= TermAttr.Dim; break;
                case 3: _pen.Attr |= TermAttr.Italic; break;
                case 4: _pen.Attr |= TermAttr.Underline; break;
                case 7: _pen.Attr |= TermAttr.Inverse; break;
                case 8: _pen.Attr |= TermAttr.Hidden; break;
                case 22: _pen.Attr &= ~(TermAttr.Bold | TermAttr.Dim); break;
                case 23: _pen.Attr &= ~TermAttr.Italic; break;
                case 24: _pen.Attr &= ~TermAttr.Underline; break;
                case 27: _pen.Attr &= ~TermAttr.Inverse; break;
                case 28: _pen.Attr &= ~TermAttr.Hidden; break;
                case >= 30 and <= 37: _pen.Fg = TerminalLook.Ansi16(n - 30); break;
                case 39: _pen.Fg = 0; break;
                case >= 40 and <= 47: _pen.Bg = TerminalLook.Ansi16(n - 40); break;
                case 49: _pen.Bg = 0; break;
                case >= 90 and <= 97: _pen.Fg = TerminalLook.Ansi16(n - 90 + 8); break;
                case >= 100 and <= 107: _pen.Bg = TerminalLook.Ansi16(n - 100 + 8); break;
                case 38:
                case 48:
                    i = ReadExtendedColor(i, foreground: n == 38);
                    break;
            }
        }
    }

    private int ReadExtendedColor(int index, bool foreground)
    {
        if (index + 1 >= _params.Count) return index;
        var mode = _params[index + 1];
        if (mode == 5 && index + 2 < _params.Count)
        {
            var color = TerminalLook.Ansi256(_params[index + 2]);
            if (foreground) _pen.Fg = color; else _pen.Bg = color;
            return index + 2;
        }
        if (mode == 2 && index + 4 < _params.Count)
        {
            var color = TerminalLook.Pack(
                (byte)Math.Clamp(_params[index + 2], 0, 255),
                (byte)Math.Clamp(_params[index + 3], 0, 255),
                (byte)Math.Clamp(_params[index + 4], 0, 255));
            if (foreground) _pen.Fg = color; else _pen.Bg = color;
            return index + 4;
        }
        return index;
    }

    private void PutCodepoint(int codepoint)
    {
        if (codepoint < 32) return;
        if (_wrapPending)
        {
            CursorX = 0;
            LineFeed();
            _wrapPending = false;
        }
        var cell = _pen;
        cell.Codepoint = codepoint;
        _screen[CursorY][CursorX] = cell;
        if (CursorX == Cols - 1) _wrapPending = true;
        else CursorX++;
        ScrollOffset = 0;
    }

    private void LineFeed()
    {
        _wrapPending = false;
        if (CursorY == _scrollBottom) ScrollUp(1);
        else if (CursorY < Rows - 1) CursorY++;
    }

    private void ReverseIndex()
    {
        _wrapPending = false;
        if (CursorY == _scrollTop) ScrollDown(1);
        else if (CursorY > 0) CursorY--;
    }

    private void ScrollUp(int count)
    {
        count = Math.Clamp(count, 1, _scrollBottom - _scrollTop + 1);
        for (var n = 0; n < count; n++)
        {
            if (!_onAlt && _scrollTop == 0 && _scrollBottom == Rows - 1)
            {
                _scrollback.Add(CopyLine(_screen[0]));
                if (_scrollback.Count > MaxScrollback) _scrollback.RemoveAt(0);
            }
            for (var y = _scrollTop; y < _scrollBottom; y++)
                _screen[y] = _screen[y + 1];
            _screen[_scrollBottom] = BlankLine(Cols);
        }
    }

    private void ScrollDown(int count)
    {
        count = Math.Clamp(count, 1, _scrollBottom - _scrollTop + 1);
        for (var n = 0; n < count; n++)
        {
            for (var y = _scrollBottom; y > _scrollTop; y--)
                _screen[y] = _screen[y - 1];
            _screen[_scrollTop] = BlankLine(Cols);
        }
    }

    private void EraseDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseLine(0);
                for (var y = CursorY + 1; y < Rows; y++) ClearLine(y);
                break;
            case 1:
                EraseLine(1);
                for (var y = 0; y < CursorY; y++) ClearLine(y);
                break;
            default:
                for (var y = 0; y < Rows; y++) ClearLine(y);
                break;
        }
    }

    private void EraseLine(int mode)
    {
        var line = _screen[CursorY];
        var start = mode == 0 ? CursorX : 0;
        var end = mode == 1 ? CursorX : Cols - 1;
        if (mode == 2) { start = 0; end = Cols - 1; }
        for (var x = start; x <= end; x++) line[x] = BlankPen();
    }

    private void EraseChars(int count)
    {
        var end = Math.Min(Cols, CursorX + count);
        for (var x = CursorX; x < end; x++) _screen[CursorY][x] = BlankPen();
    }

    private void InsertChars(int count)
    {
        var line = _screen[CursorY];
        count = Math.Min(count, Cols - CursorX);
        for (var x = Cols - 1; x >= CursorX + count; x--) line[x] = line[x - count];
        for (var x = CursorX; x < CursorX + count; x++) line[x] = BlankPen();
    }

    private void DeleteChars(int count)
    {
        var line = _screen[CursorY];
        count = Math.Min(count, Cols - CursorX);
        for (var x = CursorX; x < Cols - count; x++) line[x] = line[x + count];
        for (var x = Cols - count; x < Cols; x++) line[x] = BlankPen();
    }

    private void InsertLines(int count)
    {
        if (CursorY < _scrollTop || CursorY > _scrollBottom) return;
        count = Math.Min(count, _scrollBottom - CursorY + 1);
        for (var y = _scrollBottom; y >= CursorY + count; y--) _screen[y] = _screen[y - count];
        for (var y = CursorY; y < CursorY + count; y++) _screen[y] = BlankLine(Cols);
    }

    private void DeleteLines(int count)
    {
        if (CursorY < _scrollTop || CursorY > _scrollBottom) return;
        count = Math.Min(count, _scrollBottom - CursorY + 1);
        for (var y = CursorY; y <= _scrollBottom - count; y++) _screen[y] = _screen[y + count];
        for (var y = _scrollBottom - count + 1; y <= _scrollBottom; y++) _screen[y] = BlankLine(Cols);
    }

    private void SetAltScreen(bool on, bool saveCursor)
    {
        if (on == _onAlt) return;
        if (on)
        {
            if (saveCursor) { _savedPrimaryX = CursorX; _savedPrimaryY = CursorY; }
            (_screen, _savedScreen) = (_savedScreen, _screen);
            for (var y = 0; y < Rows; y++) ClearLine(y);
            CursorX = 0;
            CursorY = 0;
            _onAlt = true;
            ScrollOffset = 0;
        }
        else
        {
            (_screen, _savedScreen) = (_savedScreen, _screen);
            _onAlt = false;
            if (saveCursor)
            {
                CursorX = Math.Clamp(_savedPrimaryX, 0, Cols - 1);
                CursorY = Math.Clamp(_savedPrimaryY, 0, Rows - 1);
            }
        }
    }

    private void SaveCursor()
    {
        _savedX = CursorX;
        _savedY = CursorY;
    }

    private void RestoreCursor()
    {
        CursorX = Math.Clamp(_savedX, 0, Cols - 1);
        CursorY = Math.Clamp(_savedY, 0, Rows - 1);
        _wrapPending = false;
    }

    private void Reset()
    {
        _pen = TermCell.Blank;
        CursorX = CursorY = 0;
        CursorVisible = true;
        ApplicationCursorKeys = false;
        BracketedPaste = false;
        _originMode = false;
        _scrollTop = 0;
        _scrollBottom = Rows - 1;
        _wrapPending = false;
        if (_onAlt) SetAltScreen(false, saveCursor: false);
        for (var y = 0; y < Rows; y++) ClearLine(y);
    }

    private int Top() => _originMode ? _scrollTop : 0;
    private int Bottom() => _originMode ? _scrollBottom : Rows - 1;

    private void ClearLine(int y)
    {
        var line = _screen[y];
        for (var x = 0; x < Cols; x++) line[x] = TermCell.Blank;
    }

    private TermCell BlankPen()
    {
        var cell = TermCell.Blank;
        cell.Bg = _pen.Bg;
        return cell;
    }

    private static TermCell[][] CreateScreen(int cols, int rows)
    {
        var screen = new TermCell[rows][];
        for (var y = 0; y < rows; y++) screen[y] = BlankLine(cols);
        return screen;
    }

    private static TermCell[] BlankLine(int cols)
    {
        var line = new TermCell[cols];
        for (var x = 0; x < cols; x++) line[x] = TermCell.Blank;
        return line;
    }

    private static TermCell[] CopyLine(TermCell[] line)
    {
        var copy = new TermCell[line.Length];
        Array.Copy(line, copy, line.Length);
        return copy;
    }

    private static TermCell[][] ResizeScreen(TermCell[][] source, int oldCols, int oldRows, int cols, int rows)
    {
        var next = CreateScreen(cols, rows);
        var copyRows = Math.Min(oldRows, rows);
        var copyCols = Math.Min(oldCols, cols);
        var srcStart = Math.Max(0, oldRows - rows);
        var dstStart = Math.Max(0, rows - oldRows);
        for (var y = 0; y < copyRows; y++)
            Array.Copy(source[srcStart + y], 0, next[dstStart + y], 0, copyCols);
        return next;
    }

    private static int DecodeUtf8(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var text = Encoding.UTF8.GetString(bytes);
            return text.Length == 0 ? 0xFFFD : char.ConvertToUtf32(text, 0);
        }
        catch (ArgumentException)
        {
            return 0xFFFD;
        }
    }

    private enum ParserState
    {
        Ground,
        Escape,
        Csi,
        Osc,
        OscEscape,
        Charset,
        Skip,
        SkipEscape,
    }
}
