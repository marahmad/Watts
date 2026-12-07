using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;

namespace WrenoneWatts.Converters;

public class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        bool b = value switch
        {
            bool val => val,
            string s => !string.IsNullOrWhiteSpace(s),
            int i => i != 0,
            long l => l != 0,
            double d => double.IsFinite(d) && d != 0.0,
            _ => false
        };

        if (Invert) b = !b;

        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        value is Visibility v
            ? (Invert ? v != Visibility.Visible : v == Visibility.Visible)
            : throw new NotSupportedException();
}
