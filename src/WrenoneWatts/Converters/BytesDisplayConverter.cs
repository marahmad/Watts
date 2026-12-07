using Microsoft.UI.Xaml.Data;
using WrenoneWatts.Helpers;

namespace WrenoneWatts.Converters;

public class BytesDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is ulong ulongBytes) return FormatHelper.FormatBytes(ulongBytes);
        if (value is long longBytes) return FormatHelper.FormatBytes(longBytes);
        if (value is int intBytes) return FormatHelper.FormatBytes(intBytes);
        if (value is double doubleBytes) return FormatHelper.FormatBytes((ulong)Math.Max(0, doubleBytes));
        return "--";
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}
