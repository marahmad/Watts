using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace WrenoneWatts.Converters;

public class PercentToColorBrushConverter : IValueConverter
{
    private static readonly Color DarkPrimaryColor = Color.FromArgb(255, 0x00, 0xD4, 0xAA);
    private static readonly Color DarkWarningColor = Color.FromArgb(255, 0xFF, 0xB3, 0x00);
    private static readonly Color DarkDangerColor = Color.FromArgb(255, 0xFF, 0x6B, 0x6B);

    private static readonly Color LightPrimaryColor = Color.FromArgb(255, 0x00, 0x7A, 0x63);
    private static readonly Color LightWarningColor = Color.FromArgb(255, 0xB4, 0x53, 0x09);
    private static readonly Color LightDangerColor = Color.FromArgb(255, 0xDC, 0x26, 0x26);

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        double percent = value switch
        {
            double d when double.IsFinite(d) => d,
            float f when float.IsFinite(f) => f,
            int i => i,
            long l => l,
            _ => 0.0
        };

        string brushKey;
        Color darkFallback;
        Color lightFallback;

        if (percent >= 85.0)
        {
            brushKey = "PulseDangerBrush";
            darkFallback = DarkDangerColor;
            lightFallback = LightDangerColor;
        }
        else if (percent >= 60.0)
        {
            brushKey = "PulseWarningBrush";
            darkFallback = DarkWarningColor;
            lightFallback = LightWarningColor;
        }
        else
        {
            brushKey = "PulseAccentPrimaryBrush";
            darkFallback = DarkPrimaryColor;
            lightFallback = LightPrimaryColor;
        }

        bool isLight = false;
        var app = Application.Current;
        if (app != null)
        {
            isLight = App.MainAppWindow?.Content is FrameworkElement fe && fe.ActualTheme == ElementTheme.Light;
            string themeKey = isLight ? "Light" : "Dark";

            if (app.Resources?.ThemeDictionaries != null &&
                app.Resources.ThemeDictionaries.TryGetValue(themeKey, out var dictObj) &&
                dictObj is ResourceDictionary themeDict &&
                themeDict.TryGetValue(brushKey, out var brushObj) &&
                brushObj is Brush themeBrush)
            {
                return themeBrush;
            }
        }

        return new SolidColorBrush(isLight ? lightFallback : darkFallback);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
