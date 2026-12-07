using Microsoft.UI.Xaml.Data;

namespace WrenoneWatts.Converters;

public class StringFormatConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value == null) return string.Empty;
        if (parameter is string format && !string.IsNullOrEmpty(format))
        {
            if (format.StartsWith("{}"))
            {
                format = format.Substring(2);
            }
            try
            {
                return string.Format(format, value);
            }
            catch
            {
                return value.ToString() ?? string.Empty;
            }
        }
        return value.ToString() ?? string.Empty;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}
