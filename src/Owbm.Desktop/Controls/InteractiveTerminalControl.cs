using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using Owbm.Core.Client;
using Owbm.Core.Terminal;

namespace Owbm.Desktop.Controls;

/// <summary>
/// Native Avalonia 12 interactive VT100/XTerm terminal view bound directly to a PtyWebSocketSession.
/// Renders ANSI 16/256/truecolor cells, alternate screen buffer, cursor, and handles full keyboard + resize.
/// </summary>
public sealed class InteractiveTerminalControl : Control
{
    public static readonly StyledProperty<PtyWebSocketSession?> SessionProperty =
        AvaloniaProperty.Register<InteractiveTerminalControl, PtyWebSocketSession?>(nameof(Session));

    public static readonly StyledProperty<double> TerminalFontSizeProperty =
        AvaloniaProperty.Register<InteractiveTerminalControl, double>(nameof(TerminalFontSize), 13.0);

    public PtyWebSocketSession? Session
    {
        get => GetValue(SessionProperty);
        set => SetValue(SessionProperty, value);
    }

    public double TerminalFontSize
    {
        get => GetValue(TerminalFontSizeProperty);
        set => SetValue(TerminalFontSizeProperty, Math.Clamp(value, 10.0, 24.0));
    }

    private readonly Typeface _typeface = new("Cascadia Mono, JetBrains Mono, Consolas, Courier New, monospace");
    private readonly Typeface _boldTypeface = new("Cascadia Mono, JetBrains Mono, Consolas, Courier New, monospace", FontStyle.Normal, FontWeight.Bold);
    private const double PaddingPx = 10.0;
    private const uint CanvasBgRgb = 0x0E1015;

    private double _cellWidth = 8.0;
    private double _cellHeight = 18.0;
    private ushort _lastCols;
    private ushort _lastRows;
    private int _renderPending;
    private readonly Dictionary<uint, SolidColorBrush> _brushCache = new();
    private PtyWebSocketSession? _boundSession;

    public InteractiveTerminalControl()
    {
        Focusable = true;
        ClipToBounds = true;
        MeasureCellSize();
    }

    static InteractiveTerminalControl()
    {
        SessionProperty.Changed.AddClassHandler<InteractiveTerminalControl>((ctrl, _) => ctrl.OnSessionChanged());
        TerminalFontSizeProperty.Changed.AddClassHandler<InteractiveTerminalControl>((ctrl, _) => ctrl.OnFontSizeChanged());
    }

    private void OnFontSizeChanged()
    {
        MeasureCellSize();
        _lastCols = 0;
        _lastRows = 0;
        SyncSizeToSession();
        InvalidateVisual();
    }

    private void MeasureCellSize()
    {
        var fontSize = Math.Clamp(TerminalFontSize, 10.0, 24.0);
        var ft = new FormattedText(
            "W",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            _typeface,
            fontSize,
            Brushes.White);
        _cellWidth = Math.Max(6.0, ft.WidthIncludingTrailingWhitespace);
        _cellHeight = Math.Max(14.0, Math.Ceiling(ft.Height) + 2.0);
    }

    private void OnSessionChanged()
    {
        if (_boundSession is not null)
        {
            _boundSession.Emulator.Updated -= ScheduleRender;
        }
        _boundSession = Session;
        if (_boundSession is not null)
        {
            _boundSession.Emulator.Updated += ScheduleRender;
            SyncSizeToSession();
        }
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_boundSession is not null)
            _boundSession.Emulator.Updated -= ScheduleRender;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_boundSession is not null)
        {
            _boundSession.Emulator.Updated -= ScheduleRender;
            _boundSession.Emulator.Updated += ScheduleRender;
            SyncSizeToSession();
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        SyncSizeToSession();
    }

    private void SyncSizeToSession()
    {
        if (_boundSession is null || Bounds.Width < 40 || Bounds.Height < 30)
            return;

        ushort cols = (ushort)Math.Clamp((int)((Bounds.Width - PaddingPx * 2) / _cellWidth), 20, 300);
        ushort rows = (ushort)Math.Clamp((int)((Bounds.Height - PaddingPx * 2) / _cellHeight), 6, 120);
        if (cols == _lastCols && rows == _lastRows)
            return;

        _lastCols = cols;
        _lastRows = rows;
        _ = _boundSession.ResizeAsync(cols, rows);
    }

    private void ScheduleRender()
    {
        if (Interlocked.Exchange(ref _renderPending, 1) == 1)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _renderPending, 0);
            InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size);
        var fontSize = Math.Clamp(TerminalFontSize, 10.0, 24.0);
        context.FillRectangle(GetBrush(CanvasBgRgb), rect);

        var session = _boundSession;
        if (session is null)
        {
            var hint = new FormattedText(
                "点击上方「工作区终端」或「源码终端」新建 WSL / Linux 交互式 Shell 会话",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                _typeface,
                fontSize,
                GetBrush(0x6B7487));
            context.DrawText(hint, new Point(PaddingPx + 4, PaddingPx + 4));
            return;
        }

        var snap = session.Emulator.CaptureSnapshot();
        var sb = new StringBuilder(snap.Cols);

        for (int r = 0; r < snap.Rows; r++)
        {
            double y = PaddingPx + r * _cellHeight;
            if (y > Bounds.Height) break;

            int c = 0;
            while (c < snap.Cols)
            {
                var first = snap.Grid[r, c];
                uint fg = first.Inverse ? first.BgRgb : first.FgRgb;
                uint bg = first.Inverse ? first.FgRgb : first.BgRgb;
                bool bold = first.Bold;
                bool underline = first.Underline;

                int start = c;
                sb.Clear();
                while (c < snap.Cols)
                {
                    var cell = snap.Grid[r, c];
                    uint cfg = cell.Inverse ? cell.BgRgb : cell.FgRgb;
                    uint cbg = cell.Inverse ? cell.FgRgb : cell.BgRgb;
                    if (cfg != fg || cbg != bg || cell.Bold != bold || cell.Underline != underline)
                        break;
                    sb.Append(cell.Char);
                    c++;
                }

                double x = PaddingPx + start * _cellWidth;
                double runW = (c - start) * _cellWidth;
                if (bg != TerminalCell.DefaultBg)
                {
                    context.FillRectangle(GetBrush(bg), new Rect(x, y, runW + 0.5, _cellHeight));
                }

                string runText = sb.ToString();
                if (!string.IsNullOrWhiteSpace(runText))
                {
                    var ft = new FormattedText(
                        runText,
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        bold ? _boldTypeface : _typeface,
                        fontSize,
                        GetBrush(fg));
                    context.DrawText(ft, new Point(x, y));
                }

                if (underline)
                {
                    var pen = new Pen(GetBrush(fg), 1);
                    context.DrawLine(pen, new Point(x, y + _cellHeight - 2), new Point(x + runW, y + _cellHeight - 2));
                }
            }
        }

        // Draw cursor
        if (snap.CursorVisible && snap.CursorRow >= 0 && snap.CursorRow < snap.Rows && snap.CursorCol >= 0 && snap.CursorCol < snap.Cols)
        {
            double cx = PaddingPx + snap.CursorCol * _cellWidth;
            double cy = PaddingPx + snap.CursorRow * _cellHeight;
            var cursorRect = new Rect(cx, cy, _cellWidth, _cellHeight);
            if (IsFocused)
            {
                context.FillRectangle(GetBrush(0x61AFEF, 0xA0), cursorRect);
            }
            else
            {
                context.DrawRectangle(null, new Pen(GetBrush(0x61AFEF), 1.2), cursorRect);
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_boundSession is null) return;
        int lines = (int)Math.Round(e.Delta.Y * 3);
        if (lines != 0)
        {
            _boundSession.Emulator.ScrollBy(lines);
            e.Handled = true;
        }
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (_boundSession is null || string.IsNullOrEmpty(e.Text))
            return;
        // Ignore control chars handled in OnKeyDown
        if (e.Text.Length == 1 && e.Text[0] < 0x20)
            return;

        _boundSession.Emulator.ScrollToBottom();
        _ = _boundSession.SendTextAsync(e.Text);
        e.Handled = true;
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var session = _boundSession;
        if (session is null)
            return;

        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // Let Ctrl+= / Ctrl+- / Ctrl+0 and Ctrl+Shift+P bubble to window zoom / command palette
        if (ctrl && !shift && (e.Key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract or Key.D0 or Key.NumPad0))
            return;
        if (ctrl && shift && e.Key == Key.P)
            return;

        // Ctrl+Shift+C: Copy visible terminal text
        if (ctrl && shift && e.Key == Key.C)
        {
            var clip = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clip is not null)
                await clip.SetTextAsync(session.Emulator.GetVisiblePlainText());
            e.Handled = true;
            return;
        }

        // Ctrl+Shift+V: Paste clipboard text to PTY
        if (ctrl && shift && e.Key == Key.V)
        {
            var clip = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clip is not null)
            {
                var pasted = await clip.TryGetTextAsync();
                if (!string.IsNullOrEmpty(pasted))
                {
                    session.Emulator.ScrollToBottom();
                    await session.SendTextAsync(pasted.Replace("\r\n", "\r").Replace("\n", "\r"));
                }
            }
            e.Handled = true;
            return;
        }

        // Ctrl+A..Z control codes
        if (ctrl && !shift && e.Key >= Key.A && e.Key <= Key.Z)
        {
            byte code = (byte)(1 + (e.Key - Key.A));
            session.Emulator.ScrollToBottom();
            await session.SendInputAsync(new[] { code });
            e.Handled = true;
            return;
        }

        bool appCursor = session.Emulator.ApplicationCursorKeys;
        string? seq = e.Key switch
        {
            Key.Enter => "\r",
            Key.Back => "\x7f",
            Key.Tab => shift ? "\x1b[Z" : "\t",
            Key.Escape => "\x1b",
            Key.Up => appCursor ? "\x1bOA" : "\x1b[A",
            Key.Down => appCursor ? "\x1bOB" : "\x1b[B",
            Key.Right => appCursor ? "\x1bOC" : "\x1b[C",
            Key.Left => appCursor ? "\x1bOD" : "\x1b[D",
            Key.Home => "\x1b[H",
            Key.End => "\x1b[F",
            Key.Insert => "\x1b[2~",
            Key.Delete => "\x1b[3~",
            Key.PageUp => "\x1b[5~",
            Key.PageDown => "\x1b[6~",
            Key.F1 => "\x1bOP",
            Key.F2 => "\x1bOQ",
            Key.F3 => "\x1bOR",
            Key.F4 => "\x1bOS",
            Key.F5 => "\x1b[15~",
            Key.F6 => "\x1b[17~",
            Key.F7 => "\x1b[18~",
            Key.F8 => "\x1b[19~",
            Key.F9 => "\x1b[20~",
            Key.F10 => "\x1b[21~",
            Key.F11 => "\x1b[23~",
            Key.F12 => "\x1b[24~",
            _ => null
        };

        if (seq is not null)
        {
            session.Emulator.ScrollToBottom();
            await session.SendTextAsync(seq);
            e.Handled = true;
        }
    }

    private SolidColorBrush GetBrush(uint rgb, byte alpha = 0xFF)
    {
        uint key = ((uint)alpha << 24) | (rgb & 0xFFFFFF);
        if (!_brushCache.TryGetValue(key, out var brush))
        {
            byte r = (byte)((rgb >> 16) & 0xFF);
            byte g = (byte)((rgb >> 8) & 0xFF);
            byte b = (byte)(rgb & 0xFF);
            brush = new SolidColorBrush(Color.FromArgb(alpha, r, g, b));
            _brushCache[key] = brush;
        }
        return brush;
    }
}
