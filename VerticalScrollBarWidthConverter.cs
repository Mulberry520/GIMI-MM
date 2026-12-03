using System.Globalization;
using System.Windows.Data;

namespace ModManager;

internal sealed class VerticalScrollBarWidthConverter : IValueConverter
{
    public const double MinimumExpandedWidth = 10;

    public static double ExpandedWidth(double systemWidth) => Math.Max(MinimumExpandedWidth, systemWidth);
    public static double SlimWidth(double systemWidth) => ExpandedWidth(systemWidth) / 2;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => SlimWidth((double)value);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
