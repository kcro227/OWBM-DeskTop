using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Owbm.Desktop.Controls;

/// <summary>
/// Realistic terminal line renderer for Live Task Output & Archived Build Logs.
/// Parses full ANSI SGR escape sequences (16/256/24-bit RGB, Bold/Dim/Italic/Underline/Inverse)
/// and carriage-return overwrites (\r), falls back to compiler/make/OpenWrt terminal syntax coloring
/// for plain uncolored lines, and overlays case-insensitive search match highlights.
/// </summary>
public sealed class AnsiTextBlock : TextBlock
{
    public static readonly StyledProperty<string?> RawLineProperty =
        AvaloniaProperty.Register<AnsiTextBlock, string?>(nameof(RawLine));

    public static readonly StyledProperty<string?> HighlightTermProperty =
        AvaloniaProperty.Register<AnsiTextBlock, string?>(nameof(HighlightTerm));

    public static readonly StyledProperty<IBrush?> HighlightBackgroundProperty =
        AvaloniaProperty.Register<AnsiTextBlock, IBrush?>(
            nameof(HighlightBackground),
            new SolidColorBrush(Color.FromArgb(0x78, 0x3B, 0x82, 0xF6)));

    public static readonly StyledProperty<IBrush?> HighlightForegroundProperty =
        AvaloniaProperty.Register<AnsiTextBlock, IBrush?>(
            nameof(HighlightForeground),
            Brushes.White);

    public static readonly StyledProperty<bool> EnableSyntaxFallbackProperty =
        AvaloniaProperty.Register<AnsiTextBlock, bool>(nameof(EnableSyntaxFallback), true);

    public string? RawLine
    {
        get => GetValue(RawLineProperty);
        set => SetValue(RawLineProperty, value);
    }

    public string? HighlightTerm
    {
        get => GetValue(HighlightTermProperty);
        set => SetValue(HighlightTermProperty, value);
    }

    public IBrush? HighlightBackground
    {
        get => GetValue(HighlightBackgroundProperty);
        set => SetValue(HighlightBackgroundProperty, value);
    }

    public IBrush? HighlightForeground
    {
        get => GetValue(HighlightForegroundProperty);
        set => SetValue(HighlightForegroundProperty, value);
    }

    public bool EnableSyntaxFallback
    {
        get => GetValue(EnableSyntaxFallbackProperty);
        set => SetValue(EnableSyntaxFallbackProperty, value);
    }

    // One Dark / Warp inspired 16-color terminal palette
    private static readonly uint[] Palette16 =
    [
        0x4B5263, // 0 black (readable on #0E1015)
        0xF87171, // 1 red
        0x4ADE80, // 2 green
        0xFBBF24, // 3 yellow
        0x60A5FA, // 4 blue
        0xC084FC, // 5 magenta
        0x22D3EE, // 6 cyan
        0xD4DAE6, // 7 white
        0x6B7487, // 8 bright black
        0xFCA5A5, // 9 bright red
        0x86EFAC, // 10 bright green
        0xFDE047, // 11 bright yellow
        0x93C5FD, // 12 bright blue
        0xE879F9, // 13 bright magenta
        0x67E8F9, // 14 bright cyan
        0xF8FAFC  // 15 bright white
    ];

    private const uint DefaultFgRgb = 0xD4DAE6;
    private const uint DefaultBgRgb = 0x0E1015;

    private static readonly Dictionary<uint, SolidColorBrush> BrushCache = new();

    private static readonly IBrush SynDefault = GetBrush(DefaultFgRgb);
    private static readonly IBrush SynDim = GetBrush(0x7B859A);
    private static readonly IBrush SynCyan = GetBrush(0x38BDF8);
    private static readonly IBrush SynBlue = GetBrush(0x60A5FA);
    private static readonly IBrush SynGreen = GetBrush(0x4ADE80);
    private static readonly IBrush SynAmber = GetBrush(0xFBBF24);
    private static readonly IBrush SynRed = GetBrush(0xF87171);
    private static readonly IBrush SynPurple = GetBrush(0xC084FC);
    private static readonly IBrush SynBright = GetBrush(0xF1F5F9);

    private static readonly Regex MakeBracketRegex = new(@"^(\s*make(?:\[\d+\])?:?)(.*)$", RegexOptions.Compiled);
    private static readonly Regex GccDiagRegex = new(@"^([^\s:]+:\d+(?::\d+)?:)(\s*)(fatal error:|error:|warning:|note:)(.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex TokenHighlightRegex = new(
        @"(fatal error:|error:|ERROR:|WARNING:|warning:|note:|Error \d+|\*\*\*|成功：|警告：|错误：|failed|succeeded)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly record struct StyledSpan(
        string Text,
        IBrush? Foreground,
        IBrush? Background,
        bool Bold,
        bool Italic,
        bool Underline);

    static AnsiTextBlock()
    {
        RawLineProperty.Changed.AddClassHandler<AnsiTextBlock>((tb, _) => tb.Rebuild());
        HighlightTermProperty.Changed.AddClassHandler<AnsiTextBlock>((tb, _) => tb.Rebuild());
        HighlightBackgroundProperty.Changed.AddClassHandler<AnsiTextBlock>((tb, _) => tb.Rebuild());
        HighlightForegroundProperty.Changed.AddClassHandler<AnsiTextBlock>((tb, _) => tb.Rebuild());
        EnableSyntaxFallbackProperty.Changed.AddClassHandler<AnsiTextBlock>((tb, _) => tb.Rebuild());
    }

    private void Rebuild()
    {
        var raw = ResolveCarriageReturns(RawLine ?? string.Empty);
        var term = HighlightTerm?.Trim();

        if (raw.Length == 0)
        {
            Inlines?.Clear();
            Text = string.Empty;
            return;
        }

        List<StyledSpan> spans;
        if (raw.IndexOf('\x1B') >= 0)
        {
            spans = ParseAnsiSpans(raw);
        }
        else if (EnableSyntaxFallback)
        {
            spans = ParseSyntaxFallbackSpans(raw);
        }
        else
        {
            spans = [new StyledSpan(raw, SynDefault, null, false, false, false)];
        }

        // Fast path: single plain default span without highlight
        if (spans.Count == 1
            && string.IsNullOrEmpty(term)
            && spans[0].Background is null
            && !spans[0].Bold
            && !spans[0].Italic
            && !spans[0].Underline)
        {
            Inlines?.Clear();
            Foreground = spans[0].Foreground ?? SynDefault;
            Text = spans[0].Text;
            return;
        }

        Text = null;
        var inlines = Inlines ??= new InlineCollection();
        inlines.Clear();

        var hiBg = HighlightBackground;
        var hiFg = HighlightForeground;

        foreach (var sp in spans)
        {
            if (string.IsNullOrEmpty(sp.Text))
                continue;

            if (string.IsNullOrEmpty(term))
            {
                inlines.Add(CreateRun(sp.Text, sp.Foreground, sp.Background, sp.Bold, sp.Italic, sp.Underline));
            }
            else
            {
                int pos = 0;
                while (pos < sp.Text.Length)
                {
                    int idx = sp.Text.IndexOf(term, pos, StringComparison.OrdinalIgnoreCase);
                    if (idx < 0)
                    {
                        inlines.Add(CreateRun(sp.Text[pos..], sp.Foreground, sp.Background, sp.Bold, sp.Italic, sp.Underline));
                        break;
                    }
                    if (idx > pos)
                    {
                        inlines.Add(CreateRun(sp.Text[pos..idx], sp.Foreground, sp.Background, sp.Bold, sp.Italic, sp.Underline));
                    }
                    inlines.Add(CreateRun(
                        sp.Text.Substring(idx, term.Length),
                        hiFg,
                        hiBg,
                        bold: true,
                        sp.Italic,
                        sp.Underline));
                    pos = idx + term.Length;
                }
            }
        }
    }

    private static Run CreateRun(string text, IBrush? fg, IBrush? bg, bool bold, bool italic, bool underline)
    {
        var r = new Run(text);
        if (fg is not null) r.Foreground = fg;
        if (bg is not null) r.Background = bg;
        if (bold) r.FontWeight = FontWeight.SemiBold;
        if (italic) r.FontStyle = FontStyle.Italic;
        if (underline) r.TextDecorations = Avalonia.Media.TextDecorations.Underline;
        return r;
    }

    /// <summary>
    /// Simulates terminal carriage-return (\r) overwrite behavior (e.g. curl/wget/git progress updates).
    /// </summary>
    public static string ResolveCarriageReturns(string raw)
    {
        if (raw.IndexOf('\r') < 0)
            return raw;

        // Ignore simple trailing \r from CRLF
        var trimmed = raw.TrimEnd('\r');
        int lastCr = trimmed.LastIndexOf('\r');
        return lastCr >= 0 ? trimmed[(lastCr + 1)..] : trimmed;
    }

    private static List<StyledSpan> ParseAnsiSpans(string raw)
    {
        var spans = new List<StyledSpan>();
        var sb = new StringBuilder(raw.Length);

        uint? fg = null;
        uint? bg = null;
        bool bold = false;
        bool dim = false;
        bool italic = false;
        bool underline = false;
        bool inverse = false;

        void Flush()
        {
            if (sb.Length == 0) return;
            uint effFg = inverse ? (bg ?? DefaultBgRgb) : (fg ?? DefaultFgRgb);
            uint? effBg = inverse ? (fg ?? DefaultFgRgb) : bg;
            byte alpha = dim ? (byte)0x9E : (byte)0xFF;
            spans.Add(new StyledSpan(
                sb.ToString(),
                GetBrush(effFg, alpha),
                effBg.HasValue ? GetBrush(effBg.Value) : null,
                bold,
                italic,
                underline));
            sb.Clear();
        }

        int i = 0;
        while (i < raw.Length)
        {
            char c = raw[i];
            if (c == '\x1B' && i + 1 < raw.Length)
            {
                char next = raw[i + 1];
                if (next == '[')
                {
                    // CSI sequence: ESC [ params final
                    int j = i + 2;
                    while (j < raw.Length && !(raw[j] >= '@' && raw[j] <= '~'))
                        j++;
                    if (j < raw.Length)
                    {
                        char finalCh = raw[j];
                        if (finalCh == 'm')
                        {
                            Flush();
                            ApplySgr(raw.AsSpan(i + 2, j - (i + 2)), ref fg, ref bg, ref bold, ref dim, ref italic, ref underline, ref inverse);
                        }
                        i = j + 1;
                        continue;
                    }
                }
                else if (next == ']')
                {
                    // OSC sequence terminated by BEL (\x07) or ST (ESC \)
                    int j = i + 2;
                    while (j < raw.Length)
                    {
                        if (raw[j] == '\x07') { j++; break; }
                        if (raw[j] == '\x1B' && j + 1 < raw.Length && raw[j + 1] == '\\') { j += 2; break; }
                        j++;
                    }
                    i = j;
                    continue;
                }
            }

            if (c != '\x1B')
                sb.Append(c);
            i++;
        }

        Flush();
        return spans;
    }

    private static void ApplySgr(
        ReadOnlySpan<char> paramSpan,
        ref uint? fg,
        ref uint? bg,
        ref bool bold,
        ref bool dim,
        ref bool italic,
        ref bool underline,
        ref bool inverse)
    {
        if (paramSpan.IsEmpty)
        {
            fg = null; bg = null; bold = false; dim = false; italic = false; underline = false; inverse = false;
            return;
        }

        var parts = paramSpan.ToString().Split(';');
        var nums = new int[parts.Length];
        for (int k = 0; k < parts.Length; k++)
            nums[k] = int.TryParse(parts[k], out var v) ? v : 0;

        for (int idx = 0; idx < nums.Length; idx++)
        {
            int code = nums[idx];
            switch (code)
            {
                case 0:
                    fg = null; bg = null; bold = false; dim = false; italic = false; underline = false; inverse = false;
                    break;
                case 1: bold = true; break;
                case 2: dim = true; break;
                case 3: italic = true; break;
                case 4: underline = true; break;
                case 7: inverse = true; break;
                case 22: bold = false; dim = false; break;
                case 23: italic = false; break;
                case 24: underline = false; break;
                case 27: inverse = false; break;
                case >= 30 and <= 37:
                    fg = Palette16[(code - 30) + (bold ? 8 : 0)];
                    break;
                case 39: fg = null; break;
                case >= 40 and <= 47:
                    bg = Palette16[code - 40];
                    break;
                case 49: bg = null; break;
                case >= 90 and <= 97:
                    fg = Palette16[8 + (code - 90)];
                    break;
                case >= 100 and <= 107:
                    bg = Palette16[8 + (code - 100)];
                    break;
                case 38 or 48:
                    bool isFg = code == 38;
                    if (idx + 2 < nums.Length && nums[idx + 1] == 5)
                    {
                        uint rgb = Color256ToRgb(nums[idx + 2]);
                        if (isFg) fg = rgb; else bg = rgb;
                        idx += 2;
                    }
                    else if (idx + 4 < nums.Length && nums[idx + 1] == 2)
                    {
                        uint r = (uint)Math.Clamp(nums[idx + 2], 0, 255);
                        uint g = (uint)Math.Clamp(nums[idx + 3], 0, 255);
                        uint b = (uint)Math.Clamp(nums[idx + 4], 0, 255);
                        uint rgb = (r << 16) | (g << 8) | b;
                        if (isFg) fg = rgb; else bg = rgb;
                        idx += 4;
                    }
                    break;
            }
        }
    }

    private static uint Color256ToRgb(int n)
    {
        n = Math.Clamp(n, 0, 255);
        if (n < 16) return Palette16[n];
        if (n >= 232)
        {
            uint g = (uint)(8 + (n - 232) * 10);
            return (g << 16) | (g << 8) | g;
        }
        int c = n - 16;
        int r = c / 36;
        int gr = (c % 36) / 6;
        int b = c % 6;
        static uint Lev(int x) => x == 0 ? 0u : (uint)(55 + x * 40);
        return (Lev(r) << 16) | (Lev(gr) << 8) | Lev(b);
    }

    private static List<StyledSpan> ParseSyntaxFallbackSpans(string line)
    {
        var trimmed = line.TrimStart();

        // System / Pipeline / Env banners
        if (trimmed.StartsWith(">>>", StringComparison.Ordinal) || trimmed.StartsWith("===", StringComparison.Ordinal))
        {
            bool isFail = line.Contains("失败", StringComparison.Ordinal) || line.Contains("failed", StringComparison.OrdinalIgnoreCase);
            bool isOk = line.Contains("成功", StringComparison.Ordinal) || line.Contains("succeeded", StringComparison.OrdinalIgnoreCase) || line.Contains("完成", StringComparison.Ordinal);
            var brush = isFail ? SynRed : isOk ? SynGreen : SynCyan;
            return [new StyledSpan(line, brush, null, Bold: true, false, false)];
        }

        if (trimmed.StartsWith("[env]", StringComparison.Ordinal))
            return [new StyledSpan(line, SynCyan, null, false, false, false)];

        if (trimmed.StartsWith('#'))
            return [new StyledSpan(line, SynDim, null, false, false, false)];

        // OpenWrt timing summary lines: "time: package/foo#compile#0.10#0.02#0.12"
        if (trimmed.StartsWith("time:", StringComparison.Ordinal))
        {
            int hashIdx = line.IndexOf('#');
            if (hashIdx > 0)
            {
                return
                [
                    new StyledSpan(line[..hashIdx], SynDim, null, false, false, false),
                    new StyledSpan(line[hashIdx..], SynGreen, null, false, false, false)
                ];
            }
            return [new StyledSpan(line, SynDim, null, false, false, false)];
        }

        // OpenWrt init enable lines
        if (trimmed.StartsWith("Enabling ", StringComparison.Ordinal))
        {
            int sp = line.IndexOf("Enabling ", StringComparison.Ordinal) + 9;
            return
            [
                new StyledSpan(line[..sp], SynGreen, null, false, false, false),
                new StyledSpan(line[sp..], SynDefault, null, false, false, false)
            ];
        }

        // GCC / Clang structured diagnostic: file:line:col: error:/warning:/note: msg
        var gcc = GccDiagRegex.Match(line);
        if (gcc.Success)
        {
            var kind = gcc.Groups[3].Value;
            var kindBrush = kind.Contains("error", StringComparison.OrdinalIgnoreCase)
                ? SynRed
                : kind.Contains("warning", StringComparison.OrdinalIgnoreCase)
                    ? SynAmber
                    : SynCyan;
            return
            [
                new StyledSpan(gcc.Groups[1].Value, SynBright, null, Bold: true, false, false),
                new StyledSpan(gcc.Groups[2].Value, SynDefault, null, false, false, false),
                new StyledSpan(kind, kindBrush, null, Bold: true, false, false),
                new StyledSpan(gcc.Groups[4].Value, SynDefault, null, false, false, false)
            ];
        }

        // make[N] lines
        var mk = MakeBracketRegex.Match(line);
        if (mk.Success)
        {
            var prefix = mk.Groups[1].Value;
            var rest = mk.Groups[2].Value;
            if (rest.Contains("***", StringComparison.Ordinal) || rest.Contains("Error ", StringComparison.Ordinal))
            {
                return
                [
                    new StyledSpan(prefix, SynRed, null, Bold: true, false, false),
                    new StyledSpan(rest, SynRed, null, Bold: true, false, false)
                ];
            }
            if (rest.Contains("Entering directory", StringComparison.Ordinal) || rest.Contains("Leaving directory", StringComparison.Ordinal))
            {
                return [new StyledSpan(line, SynDim, null, false, false, false)];
            }
            // e.g. " make[3] -C package/network/utils/iproute2 compile"
            var result = new List<StyledSpan>
            {
                new StyledSpan(prefix, SynBlue, null, Bold: true, false, false)
            };
            if (rest.Contains(" -C ", StringComparison.Ordinal))
            {
                int lastSp = rest.LastIndexOf(' ');
                if (lastSp > 1 && lastSp < rest.Length - 1)
                {
                    result.Add(new StyledSpan(rest[..lastSp], SynCyan, null, false, false, false));
                    result.Add(new StyledSpan(rest[lastSp..], SynAmber, null, false, false, false));
                }
                else
                {
                    result.Add(new StyledSpan(rest, SynCyan, null, false, false, false));
                }
            }
            else
            {
                result.Add(new StyledSpan(rest, SynDefault, null, false, false, false));
            }
            return result;
        }

        // Token-level highlights (error / warning / success keywords inside arbitrary lines)
        var matches = TokenHighlightRegex.Matches(line);
        if (matches.Count > 0)
        {
            var spans = new List<StyledSpan>();
            int pos = 0;
            foreach (Match m in matches)
            {
                if (m.Index > pos)
                    spans.Add(new StyledSpan(line[pos..m.Index], SynDefault, null, false, false, false));
                var tok = m.Value;
                var b = tok.Contains("err", StringComparison.OrdinalIgnoreCase)
                        || tok.Contains("fail", StringComparison.OrdinalIgnoreCase)
                        || tok.Contains("***", StringComparison.Ordinal)
                        || tok.Contains("错误", StringComparison.Ordinal)
                    ? SynRed
                    : tok.Contains("warn", StringComparison.OrdinalIgnoreCase) || tok.Contains("警告", StringComparison.Ordinal)
                        ? SynAmber
                        : tok.Contains("note", StringComparison.OrdinalIgnoreCase)
                            ? SynPurple
                            : SynGreen;
                spans.Add(new StyledSpan(tok, b, null, Bold: true, false, false));
                pos = m.Index + m.Length;
            }
            if (pos < line.Length)
                spans.Add(new StyledSpan(line[pos..], SynDefault, null, false, false, false));
            return spans;
        }

        return [new StyledSpan(line, SynDefault, null, false, false, false)];
    }

    private static SolidColorBrush GetBrush(uint rgb, byte alpha = 0xFF)
    {
        uint key = ((uint)alpha << 24) | (rgb & 0xFFFFFF);
        lock (BrushCache)
        {
            if (!BrushCache.TryGetValue(key, out var brush))
            {
                byte r = (byte)((rgb >> 16) & 0xFF);
                byte g = (byte)((rgb >> 8) & 0xFF);
                byte b = (byte)(rgb & 0xFF);
                brush = new SolidColorBrush(Color.FromArgb(alpha, r, g, b));
                BrushCache[key] = brush;
            }
            return brush;
        }
    }
}
