using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Owbm.Desktop.Controls;

/// <summary>
/// Renders VS Code Explorer-style 1px vertical indent guide rails aligned under each ancestor chevron.
/// </summary>
public sealed class TreeIndentGuidesControl : Control
{
    public static readonly StyledProperty<int> LevelProperty =
        AvaloniaProperty.Register<TreeIndentGuidesControl, int>(nameof(Level), 0);

    public static readonly StyledProperty<double> IndentSizeProperty =
        AvaloniaProperty.Register<TreeIndentGuidesControl, double>(nameof(IndentSize), 16.0);

    public static readonly StyledProperty<IBrush?> GuideBrushProperty =
        AvaloniaProperty.Register<TreeIndentGuidesControl, IBrush?>(nameof(GuideBrush));

    static TreeIndentGuidesControl()
    {
        AffectsMeasure<TreeIndentGuidesControl>(LevelProperty, IndentSizeProperty);
        AffectsRender<TreeIndentGuidesControl>(LevelProperty, IndentSizeProperty, GuideBrushProperty);
    }

    public int Level
    {
        get => GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    public double IndentSize
    {
        get => GetValue(IndentSizeProperty);
        set => SetValue(IndentSizeProperty, value);
    }

    public IBrush? GuideBrush
    {
        get => GetValue(GuideBrushProperty);
        set => SetValue(GuideBrushProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int levels = Math.Max(0, Level);
        double width = levels * Math.Max(0, IndentSize);
        return new Size(width, 0);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        int levels = Level;
        double indent = IndentSize;
        var brush = GuideBrush;
        if (levels <= 0 || indent <= 0 || brush is null || Bounds.Height <= 0)
            return;

        var pen = new Pen(brush, 1.0);
        double h = Bounds.Height;
        for (int i = 0; i < levels; i++)
        {
            // Align 1px crisp guide line under the center of the parent's 16px chevron column
            double x = Math.Floor(i * indent + indent * 0.5) + 0.5;
            context.DrawLine(pen, new Point(x, 0), new Point(x, h));
        }
    }
}
