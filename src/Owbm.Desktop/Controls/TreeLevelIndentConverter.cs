using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

namespace Owbm.Desktop.Controls;

public sealed class TreeLevelIndentConverter : IValueConverter
{
    public double IndentSize { get; set; } = 14.0;

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is int level && level > 0)
            return new Thickness(level * IndentSize, 0, 0, 0);
        return new Thickness(0);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
