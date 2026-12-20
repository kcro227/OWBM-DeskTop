using System.Text;

namespace Owbm.Core.Terminal;

public readonly record struct TerminalCell(
    char Char,
    uint FgRgb,
    uint BgRgb,
    bool Bold,
    bool Dim,
    bool Underline,
    bool Inverse)
{
    public const uint DefaultFg = 0xE2E8F0;
    public const uint DefaultBg = 0x0E1117;

    public static TerminalCell Blank(uint fg = DefaultFg, uint bg = DefaultBg)
        => new(' ', fg, bg, false, false, false, false);
}

public sealed record TerminalSnapshot(
    int Cols,
    int Rows,
    int CursorCol,
    int CursorRow,
    bool CursorVisible,
    bool IsAltScreen,
    int TotalScrollbackLines,
    int ScrollOffset,
    string Title,
    TerminalCell[,] Grid);

/// <summary>
/// Thread-safe VT100 / XTerm screen emulator supporting ANSI 16/256/truecolor SGR,
/// CSI cursor/erase/scroll operations, alternate screen buffer (?1049h/l for vim/htop/menuconfig),
/// scrollback history, and streaming UTF-8 decoding across arbitrary WebSocket frame boundaries.
/// </summary>
public sealed class Vt100Emulator
{
    private const int MaxScrollback = 3000;

    private static readonly uint[] Palette16 =
    [
        0x1E222A, 0xE06C75, 0x98C379, 0xE5C07B, 0x61AFEF, 0xC678DD, 0x56B6C2, 0xABB2BF,
        0x5C6370, 0xFF7A85, 0xB5E890, 0xFFD68A, 0x7DC4FF, 0xDDA0F5, 0x73D7E3, 0xFFFFFF
    ];

    private readonly object _lock = new();
    private readonly Decoder _utf8Decoder = Encoding.UTF8.GetDecoder();
    private readonly List<TerminalCell[]> _scrollback = new();
    private readonly StringBuilder _csiBuf = new();
    private readonly StringBuilder _oscBuf = new();

    private TerminalCell[,] _screen;
    private TerminalCell[,]? _savedMainScreen;
    private int _savedMainCursorCol;
    private int _savedMainCursorRow;
    private int _savedCursorCol;
    private int _savedCursorRow;

    private int _cols;
    private int _rows;
    private int _cursorCol;
    private int _cursorRow;
    private int _scrollTop;
    private int _scrollBottom;
    private bool _cursorVisible = true;
    private bool _altScreen;
    private bool _wrapPending;
    private int _scrollOffset;

    private uint _fg = TerminalCell.DefaultFg;
    private uint _bg = TerminalCell.DefaultBg;
    private bool _bold;
    private bool _dim;
    private bool _underline;
    private bool _inverse;

    private ParseState _parseState = ParseState.Normal;
    private string _title = string.Empty;

    public bool ApplicationCursorKeys { get; private set; }
    public event Action? Updated;

    private enum ParseState
    {
        Normal,
        Escape,
        Csi,
        Osc,
        OscEscape,
        Charset
    }

    public Vt100Emulator(int cols = 100, int rows = 26)
    {
        _cols = Math.Clamp(cols, 10, 400);
        _rows = Math.Clamp(rows, 4, 200);
        _scrollTop = 0;
        _scrollBottom = _rows - 1;
        _screen = CreateBlankGrid(_cols, _rows);
    }

    public void Feed(ReadOnlySpan<byte> utf8Bytes)
    {
        if (utf8Bytes.IsEmpty)
            return;

        char[] chars = new char[Encoding.UTF8.GetMaxCharCount(utf8Bytes.Length)];
        int count;
        lock (_lock)
        {
            count = _utf8Decoder.GetChars(utf8Bytes, chars, flush: false);
            for (int i = 0; i < count; i++)
            {
                ProcessChar(chars[i]);
            }
        }
        Updated?.Invoke();
    }

    public void FeedText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        lock (_lock)
        {
            foreach (char ch in text)
                ProcessChar(ch);
        }
        Updated?.Invoke();
    }

    public void Resize(int cols, int rows)
    {
        cols = Math.Clamp(cols, 10, 400);
        rows = Math.Clamp(rows, 4, 200);
        lock (_lock)
        {
            if (cols == _cols && rows == _rows)
                return;

            var next = CreateBlankGrid(cols, rows);
            int copyRows = Math.Min(_rows, rows);
            int copyCols = Math.Min(_cols, cols);
            for (int r = 0; r < copyRows; r++)
            {
                for (int c = 0; c < copyCols; c++)
                    next[r, c] = _screen[r, c];
            }

            _screen = next;
            _cols = cols;
            _rows = rows;
            _cursorCol = Math.Clamp(_cursorCol, 0, _cols - 1);
            _cursorRow = Math.Clamp(_cursorRow, 0, _rows - 1);
            _scrollTop = 0;
            _scrollBottom = _rows - 1;
            _wrapPending = false;
            _scrollOffset = Math.Clamp(_scrollOffset, 0, _scrollback.Count);
        }
        Updated?.Invoke();
    }

    public void ScrollBy(int deltaLines)
    {
        lock (_lock)
        {
            if (_altScreen)
            {
                _scrollOffset = 0;
                return;
            }
            _scrollOffset = Math.Clamp(_scrollOffset + deltaLines, 0, _scrollback.Count);
        }
        Updated?.Invoke();
    }

    public void ScrollToBottom()
    {
        lock (_lock)
        {
            if (_scrollOffset == 0) return;
            _scrollOffset = 0;
        }
        Updated?.Invoke();
    }

    public TerminalSnapshot CaptureSnapshot()
    {
        lock (_lock)
        {
            var view = new TerminalCell[_rows, _cols];
            if (_altScreen || _scrollOffset == 0)
            {
                Array.Copy(_screen, view, _screen.Length);
            }
            else
            {
                int sbCount = _scrollback.Count;
                int startGlobal = Math.Max(0, sbCount - _scrollOffset);
                for (int r = 0; r < _rows; r++)
                {
                    int g = startGlobal + r;
                    if (g < sbCount)
                    {
                        var line = _scrollback[g];
                        int copy = Math.Min(_cols, line.Length);
                        for (int c = 0; c < copy; c++)
                            view[r, c] = line[c];
                        for (int c = copy; c < _cols; c++)
                            view[r, c] = TerminalCell.Blank();
                    }
                    else
                    {
                        int sr = g - sbCount;
                        if (sr >= 0 && sr < _rows)
                        {
                            for (int c = 0; c < _cols; c++)
                                view[r, c] = _screen[sr, c];
                        }
                    }
                }
            }

            return new TerminalSnapshot(
                _cols,
                _rows,
                _cursorCol,
                _cursorRow,
                _cursorVisible && _scrollOffset == 0,
                _altScreen,
                _scrollback.Count,
                _scrollOffset,
                _title,
                view);
        }
    }

    public string GetVisiblePlainText()
    {
        var snap = CaptureSnapshot();
        var sb = new StringBuilder();
        for (int r = 0; r < snap.Rows; r++)
        {
            var line = new char[snap.Cols];
            for (int c = 0; c < snap.Cols; c++)
                line[c] = snap.Grid[r, c].Char;
            sb.AppendLine(new string(line).TrimEnd());
        }
        return sb.ToString().TrimEnd();
    }

    private void ProcessChar(char ch)
    {
        switch (_parseState)
        {
            case ParseState.Normal:
                ProcessNormal(ch);
                break;
            case ParseState.Escape:
                ProcessEscape(ch);
                break;
            case ParseState.Csi:
                ProcessCsi(ch);
                break;
            case ParseState.Osc:
                if (ch == '\x07')
                {
                    ApplyOsc(_oscBuf.ToString());
                    _oscBuf.Clear();
                    _parseState = ParseState.Normal;
                }
                else if (ch == '\x1B')
                {
                    _parseState = ParseState.OscEscape;
                }
                else if (_oscBuf.Length < 1024)
                {
                    _oscBuf.Append(ch);
                }
                break;
            case ParseState.OscEscape:
                if (ch == '\\')
                {
                    ApplyOsc(_oscBuf.ToString());
                }
                _oscBuf.Clear();
                _parseState = ParseState.Normal;
                break;
            case ParseState.Charset:
                // Consume 1 charset designator byte (e.g. ESC ( B)
                _parseState = ParseState.Normal;
                break;
        }
    }

    private void ProcessNormal(char ch)
    {
        switch (ch)
        {
            case '\x1B':
                _parseState = ParseState.Escape;
                return;
            case '\r':
                _cursorCol = 0;
                _wrapPending = false;
                return;
            case '\n':
            case '\v':
            case '\f':
                LineFeed();
                return;
            case '\b':
                if (_cursorCol > 0) _cursorCol--;
                _wrapPending = false;
                return;
            case '\t':
                _wrapPending = false;
                _cursorCol = Math.Min(_cols - 1, ((_cursorCol / 8) + 1) * 8);
                return;
            case '\x07':
                return;
            default:
                if (ch < ' ')
                    return;
                PutPrintable(ch);
                return;
        }
    }

    private void ProcessEscape(char ch)
    {
        switch (ch)
        {
            case '[':
                _csiBuf.Clear();
                _parseState = ParseState.Csi;
                break;
            case ']':
                _oscBuf.Clear();
                _parseState = ParseState.Osc;
                break;
            case '(':
            case ')':
            case '*':
            case '+':
                _parseState = ParseState.Charset;
                break;
            case '7':
                _savedCursorCol = _cursorCol;
                _savedCursorRow = _cursorRow;
                _parseState = ParseState.Normal;
                break;
            case '8':
                _cursorCol = Math.Clamp(_savedCursorCol, 0, _cols - 1);
                _cursorRow = Math.Clamp(_savedCursorRow, 0, _rows - 1);
                _wrapPending = false;
                _parseState = ParseState.Normal;
                break;
            case 'M':
                ReverseIndex();
                _parseState = ParseState.Normal;
                break;
            case 'c':
                FullReset();
                _parseState = ParseState.Normal;
                break;
            default:
                _parseState = ParseState.Normal;
                break;
        }
    }

    private void ProcessCsi(char ch)
    {
        if (ch >= '@' && ch <= '~')
        {
            ExecuteCsi(_csiBuf.ToString(), ch);
            _csiBuf.Clear();
            _parseState = ParseState.Normal;
        }
        else if (_csiBuf.Length < 256)
        {
            _csiBuf.Append(ch);
        }
    }

    private void ExecuteCsi(string rawParams, char cmd)
    {
        bool isPrivate = rawParams.StartsWith('?');
        string cleaned = isPrivate ? rawParams[1..] : rawParams;
        int[] p = ParseParams(cleaned);
        int P(int idx, int def) => idx < p.Length && p[idx] > 0 ? p[idx] : def;
        int P0(int idx, int def) => idx < p.Length && p[idx] >= 0 ? p[idx] : def;

        if (isPrivate)
        {
            bool enable = cmd == 'h';
            if (cmd is 'h' or 'l')
            {
                foreach (var mode in p)
                {
                    switch (mode)
                    {
                        case 1:
                            ApplicationCursorKeys = enable;
                            break;
                        case 25:
                            _cursorVisible = enable;
                            break;
                        case 47:
                        case 1047:
                        case 1049:
                            SwitchAltScreen(enable);
                            break;
                    }
                }
            }
            return;
        }

        switch (cmd)
        {
            case 'A':
                _cursorRow = Math.Max(_scrollTop, _cursorRow - P(0, 1));
                _wrapPending = false;
                break;
            case 'B':
                _cursorRow = Math.Min(_scrollBottom, _cursorRow + P(0, 1));
                _wrapPending = false;
                break;
            case 'C':
                _cursorCol = Math.Min(_cols - 1, _cursorCol + P(0, 1));
                _wrapPending = false;
                break;
            case 'D':
                _cursorCol = Math.Max(0, _cursorCol - P(0, 1));
                _wrapPending = false;
                break;
            case 'E':
                _cursorRow = Math.Min(_rows - 1, _cursorRow + P(0, 1));
                _cursorCol = 0;
                _wrapPending = false;
                break;
            case 'F':
                _cursorRow = Math.Max(0, _cursorRow - P(0, 1));
                _cursorCol = 0;
                _wrapPending = false;
                break;
            case 'G':
                _cursorCol = Math.Clamp(P(0, 1) - 1, 0, _cols - 1);
                _wrapPending = false;
                break;
            case 'd':
                _cursorRow = Math.Clamp(P(0, 1) - 1, 0, _rows - 1);
                _wrapPending = false;
                break;
            case 'H':
            case 'f':
                _cursorRow = Math.Clamp(P(0, 1) - 1, 0, _rows - 1);
                _cursorCol = Math.Clamp(P(1, 1) - 1, 0, _cols - 1);
                _wrapPending = false;
                break;
            case 'J':
                EraseDisplay(P0(0, 0));
                break;
            case 'K':
                EraseLine(P0(0, 0));
                break;
            case 'L':
                InsertLines(P(0, 1));
                break;
            case 'M':
                DeleteLines(P(0, 1));
                break;
            case 'P':
                DeleteChars(P(0, 1));
                break;
            case '@':
                InsertChars(P(0, 1));
                break;
            case 'X':
                EraseChars(P(0, 1));
                break;
            case 'S':
                ScrollUpRegion(P(0, 1), pushToScrollback: !_altScreen && _scrollTop == 0);
                break;
            case 'T':
                ScrollDownRegion(P(0, 1));
                break;
            case 'r':
                int top = Math.Clamp(P(0, 1) - 1, 0, _rows - 1);
                int bot = Math.Clamp(P(1, _rows) - 1, 0, _rows - 1);
                if (top < bot)
                {
                    _scrollTop = top;
                    _scrollBottom = bot;
                }
                else
                {
                    _scrollTop = 0;
                    _scrollBottom = _rows - 1;
                }
                _cursorCol = 0;
                _cursorRow = 0;
                _wrapPending = false;
                break;
            case 's':
                _savedCursorCol = _cursorCol;
                _savedCursorRow = _cursorRow;
                break;
            case 'u':
                _cursorCol = Math.Clamp(_savedCursorCol, 0, _cols - 1);
                _cursorRow = Math.Clamp(_savedCursorRow, 0, _rows - 1);
                _wrapPending = false;
                break;
            case 'm':
                ApplySgr(p);
                break;
        }
    }

    private void ApplySgr(int[] codes)
    {
        if (codes.Length == 0)
        {
            ResetAttributes();
            return;
        }

        for (int i = 0; i < codes.Length; i++)
        {
            int c = codes[i] < 0 ? 0 : codes[i];
            switch (c)
            {
                case 0:
                    ResetAttributes();
                    break;
                case 1:
                    _bold = true;
                    break;
                case 2:
                    _dim = true;
                    break;
                case 4:
                    _underline = true;
                    break;
                case 7:
                    _inverse = true;
                    break;
                case 22:
                    _bold = false;
                    _dim = false;
                    break;
                case 24:
                    _underline = false;
                    break;
                case 27:
                    _inverse = false;
                    break;
                case >= 30 and <= 37:
                    _fg = Palette16[c - 30];
                    break;
                case 39:
                    _fg = TerminalCell.DefaultFg;
                    break;
                case >= 40 and <= 47:
                    _bg = Palette16[c - 40];
                    break;
                case 49:
                    _bg = TerminalCell.DefaultBg;
                    break;
                case >= 90 and <= 97:
                    _fg = Palette16[c - 90 + 8];
                    break;
                case >= 100 and <= 107:
                    _bg = Palette16[c - 100 + 8];
                    break;
                case 38 or 48:
                    bool isFg = c == 38;
                    if (i + 2 < codes.Length && codes[i + 1] == 5)
                    {
                        uint rgb = Color256(codes[i + 2]);
                        if (isFg) _fg = rgb; else _bg = rgb;
                        i += 2;
                    }
                    else if (i + 4 < codes.Length && codes[i + 1] == 2)
                    {
                        uint r = (uint)Math.Clamp(codes[i + 2], 0, 255);
                        uint g = (uint)Math.Clamp(codes[i + 3], 0, 255);
                        uint b = (uint)Math.Clamp(codes[i + 4], 0, 255);
                        uint rgb = (r << 16) | (g << 8) | b;
                        if (isFg) _fg = rgb; else _bg = rgb;
                        i += 4;
                    }
                    break;
            }
        }
    }

    private void ResetAttributes()
    {
        _fg = TerminalCell.DefaultFg;
        _bg = TerminalCell.DefaultBg;
        _bold = false;
        _dim = false;
        _underline = false;
        _inverse = false;
    }

    private void PutPrintable(char ch)
    {
        if (_wrapPending)
        {
            _cursorCol = 0;
            LineFeed();
            _wrapPending = false;
        }

        _screen[_cursorRow, _cursorCol] = new TerminalCell(
            ch, _fg, _bg, _bold, _dim, _underline, _inverse);

        if (_cursorCol + 1 >= _cols)
            _wrapPending = true;
        else
            _cursorCol++;
    }

    private void LineFeed()
    {
        _wrapPending = false;
        if (_cursorRow == _scrollBottom)
        {
            ScrollUpRegion(1, pushToScrollback: !_altScreen && _scrollTop == 0 && _scrollBottom == _rows - 1);
        }
        else if (_cursorRow < _rows - 1)
        {
            _cursorRow++;
        }
    }

    private void ReverseIndex()
    {
        _wrapPending = false;
        if (_cursorRow == _scrollTop)
            ScrollDownRegion(1);
        else if (_cursorRow > 0)
            _cursorRow--;
    }

    private void ScrollUpRegion(int lines, bool pushToScrollback)
    {
        lines = Math.Clamp(lines, 1, _scrollBottom - _scrollTop + 1);
        if (pushToScrollback)
        {
            for (int l = 0; l < lines; l++)
            {
                var rowCopy = new TerminalCell[_cols];
                for (int c = 0; c < _cols; c++)
                    rowCopy[c] = _screen[_scrollTop + l, c];
                _scrollback.Add(rowCopy);
                if (_scrollback.Count > MaxScrollback)
                    _scrollback.RemoveAt(0);
            }
        }

        for (int r = _scrollTop; r <= _scrollBottom - lines; r++)
        {
            for (int c = 0; c < _cols; c++)
                _screen[r, c] = _screen[r + lines, c];
        }
        var blank = TerminalCell.Blank(_fg, _bg);
        for (int r = _scrollBottom - lines + 1; r <= _scrollBottom; r++)
        {
            for (int c = 0; c < _cols; c++)
                _screen[r, c] = blank;
        }
    }

    private void ScrollDownRegion(int lines)
    {
        lines = Math.Clamp(lines, 1, _scrollBottom - _scrollTop + 1);
        for (int r = _scrollBottom; r >= _scrollTop + lines; r--)
        {
            for (int c = 0; c < _cols; c++)
                _screen[r, c] = _screen[r - lines, c];
        }
        var blank = TerminalCell.Blank(_fg, _bg);
        for (int r = _scrollTop; r < _scrollTop + lines; r++)
        {
            for (int c = 0; c < _cols; c++)
                _screen[r, c] = blank;
        }
    }

    private void EraseDisplay(int mode)
    {
        var blank = TerminalCell.Blank(_fg, _bg);
        switch (mode)
        {
            case 0:
                for (int c = _cursorCol; c < _cols; c++)
                    _screen[_cursorRow, c] = blank;
                for (int r = _cursorRow + 1; r < _rows; r++)
                    for (int c = 0; c < _cols; c++)
                        _screen[r, c] = blank;
                break;
            case 1:
                for (int r = 0; r < _cursorRow; r++)
                    for (int c = 0; c < _cols; c++)
                        _screen[r, c] = blank;
                for (int c = 0; c <= _cursorCol; c++)
                    _screen[_cursorRow, c] = blank;
                break;
            case 2:
            case 3:
                for (int r = 0; r < _rows; r++)
                    for (int c = 0; c < _cols; c++)
                        _screen[r, c] = blank;
                if (mode == 3)
                    _scrollback.Clear();
                break;
        }
    }

    private void EraseLine(int mode)
    {
        var blank = TerminalCell.Blank(_fg, _bg);
        switch (mode)
        {
            case 0:
                for (int c = _cursorCol; c < _cols; c++)
                    _screen[_cursorRow, c] = blank;
                break;
            case 1:
                for (int c = 0; c <= _cursorCol; c++)
                    _screen[_cursorRow, c] = blank;
                break;
            case 2:
                for (int c = 0; c < _cols; c++)
                    _screen[_cursorRow, c] = blank;
                break;
        }
    }

    private void InsertLines(int count)
    {
        if (_cursorRow < _scrollTop || _cursorRow > _scrollBottom) return;
        int oldTop = _scrollTop;
        _scrollTop = _cursorRow;
        ScrollDownRegion(count);
        _scrollTop = oldTop;
    }

    private void DeleteLines(int count)
    {
        if (_cursorRow < _scrollTop || _cursorRow > _scrollBottom) return;
        int oldTop = _scrollTop;
        _scrollTop = _cursorRow;
        ScrollUpRegion(count, pushToScrollback: false);
        _scrollTop = oldTop;
    }

    private void DeleteChars(int count)
    {
        count = Math.Clamp(count, 1, _cols - _cursorCol);
        var blank = TerminalCell.Blank(_fg, _bg);
        for (int c = _cursorCol; c < _cols - count; c++)
            _screen[_cursorRow, c] = _screen[_cursorRow, c + count];
        for (int c = _cols - count; c < _cols; c++)
            _screen[_cursorRow, c] = blank;
    }

    private void InsertChars(int count)
    {
        count = Math.Clamp(count, 1, _cols - _cursorCol);
        var blank = TerminalCell.Blank(_fg, _bg);
        for (int c = _cols - 1; c >= _cursorCol + count; c--)
            _screen[_cursorRow, c] = _screen[_cursorRow, c - count];
        for (int c = _cursorCol; c < _cursorCol + count; c++)
            _screen[_cursorRow, c] = blank;
    }

    private void EraseChars(int count)
    {
        int end = Math.Min(_cols, _cursorCol + count);
        var blank = TerminalCell.Blank(_fg, _bg);
        for (int c = _cursorCol; c < end; c++)
            _screen[_cursorRow, c] = blank;
    }

    private void SwitchAltScreen(bool enter)
    {
        if (enter && !_altScreen)
        {
            _savedMainScreen = _screen;
            _savedMainCursorCol = _cursorCol;
            _savedMainCursorRow = _cursorRow;
            _screen = CreateBlankGrid(_cols, _rows);
            _cursorCol = 0;
            _cursorRow = 0;
            _scrollTop = 0;
            _scrollBottom = _rows - 1;
            _scrollOffset = 0;
            _altScreen = true;
            _wrapPending = false;
        }
        else if (!enter && _altScreen)
        {
            if (_savedMainScreen is not null)
            {
                _screen = CreateBlankGrid(_cols, _rows);
                int rMax = Math.Min(_rows, _savedMainScreen.GetLength(0));
                int cMax = Math.Min(_cols, _savedMainScreen.GetLength(1));
                for (int r = 0; r < rMax; r++)
                    for (int c = 0; c < cMax; c++)
                        _screen[r, c] = _savedMainScreen[r, c];
                _savedMainScreen = null;
            }
            _cursorCol = Math.Clamp(_savedMainCursorCol, 0, _cols - 1);
            _cursorRow = Math.Clamp(_savedMainCursorRow, 0, _rows - 1);
            _scrollTop = 0;
            _scrollBottom = _rows - 1;
            _altScreen = false;
            _wrapPending = false;
        }
    }

    private void ApplyOsc(string osc)
    {
        int sep = osc.IndexOf(';');
        if (sep > 0)
        {
            string code = osc[..sep];
            if (code is "0" or "2")
                _title = osc[(sep + 1)..];
        }
    }

    private void FullReset()
    {
        _altScreen = false;
        _savedMainScreen = null;
        _screen = CreateBlankGrid(_cols, _rows);
        _cursorCol = 0;
        _cursorRow = 0;
        _scrollTop = 0;
        _scrollBottom = _rows - 1;
        _cursorVisible = true;
        _wrapPending = false;
        ApplicationCursorKeys = false;
        ResetAttributes();
    }

    private static TerminalCell[,] CreateBlankGrid(int cols, int rows)
    {
        var g = new TerminalCell[rows, cols];
        var blank = TerminalCell.Blank();
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                g[r, c] = blank;
        return g;
    }

    private static int[] ParseParams(string s)
    {
        if (string.IsNullOrEmpty(s))
            return [];
        var parts = s.Split(';');
        var res = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            res[i] = int.TryParse(parts[i], out var v) ? v : -1;
        }
        return res;
    }

    private static uint Color256(int idx)
    {
        idx = Math.Clamp(idx, 0, 255);
        if (idx < 16) return Palette16[idx];
        if (idx >= 232)
        {
            uint g = (uint)(8 + (idx - 232) * 10);
            return (g << 16) | (g << 8) | g;
        }
        int n = idx - 16;
        int r = n / 36;
        int gr = (n % 36) / 6;
        int b = n % 6;
        static uint Lev(int v) => v == 0 ? 0u : (uint)(55 + v * 40);
        return (Lev(r) << 16) | (Lev(gr) << 8) | Lev(b);
    }
}
