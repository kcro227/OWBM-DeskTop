using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Owbm.Desktop.Controls;

/// <summary>
/// Lightweight TextBlock that highlights case-insensitive occurrences of HighlightTerm inside SourceText.
/// Falls back to plain Text when HighlightTerm is empty to keep virtualized scrolling fast.
/// </summary>
public sealed class HighlightTextBlock : TextBlock
{
    public static readonly StyledProperty<string?> SourceTextProperty =
        AvaloniaProperty.Register<HighlightTextBlock, string?>(nameof(SourceText));

    public static readonly StyledProperty<string?> HighlightTermProperty =
        AvaloniaProperty.Register<HighlightTextBlock, string?>(nameof(HighlightTerm));

    public static readonly StyledProperty<IBrush?> HighlightBackgroundProperty =
        AvaloniaProperty.Register<HighlightTextBlock, IBrush?>(
            nameof(HighlightBackground),
            new SolidColorBrush(Color.FromArgb(0x66, 0x3B, 0x82, 0xF6)));

    public static readonly StyledProperty<IBrush?> HighlightForegroundProperty =
        AvaloniaProperty.Register<HighlightTextBlock, IBrush?>(
            nameof(HighlightForeground),
            Brushes.White);

    public string? SourceText
    {
        get => GetValue(SourceTextProperty);
        set => SetValue(SourceTextProperty, value);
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

    static HighlightTextBlock()
    {
        SourceTextProperty.Changed.AddClassHandler<HighlightTextBlock>((tb, _) => tb.RebuildInlines());
        HighlightTermProperty.Changed.AddClassHandler<HighlightTextBlock>((tb, _) => tb.RebuildInlines());
        HighlightBackgroundProperty.Changed.AddClassHandler<HighlightTextBlock>((tb, _) => tb.RebuildInlines());
        HighlightForegroundProperty.Changed.AddClassHandler<HighlightTextBlock>((tb, _) => tb.RebuildInlines());
    }

    private void RebuildInlines()
    {
        var text = SourceText ?? string.Empty;
        var term = HighlightTerm?.Trim();

        if (string.IsNullOrEmpty(term) || text.Length == 0)
        {
            Inlines?.Clear();
            Text = text;
            return;
        }

        int firstIdx = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        if (firstIdx < 0)
        {
            Inlines?.Clear();
            Text = text;
            return;
        }

        Text = null;
        var inlines = Inlines ??= new InlineCollection();
        inlines.Clear();

        var hiBg = HighlightBackground;
        var hiFg = HighlightForeground;
        int pos = 0;

        while (pos < text.Length)
        {
            int idx = text.IndexOf(term, pos, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                inlines.Add(new Run(text[pos..]));
                break;
            }
            if (idx > pos)
            {
                inlines.Add(new Run(text[pos..idx]));
            }
            inlines.Add(new Run(text.Substring(idx, term.Length))
            {
                Background = hiBg,
                Foreground = hiFg,
                FontWeight = FontWeight.SemiBold
            });
            pos = idx + term.Length;
        }
    }
}
