using System.Globalization;
using System.Windows.Data;

namespace SimPedals.App.Views.Converters;

/// <summary>Maps a percentage (0..100) to a pixel height; the full-bar height is the converter parameter.</summary>
public sealed class PercentToHeightConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        double full = System.Convert.ToDouble(parameter, CultureInfo.InvariantCulture);
        double percent = value is double p ? Math.Clamp(p, 0, 100) : 0;
        return full * percent / 100;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
