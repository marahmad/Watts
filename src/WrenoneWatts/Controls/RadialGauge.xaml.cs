using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace WrenoneWatts.Controls;

public sealed partial class RadialGauge : UserControl
{
    private static readonly Color DarkPrimaryColor = Color.FromArgb(255, 0x00, 0xD4, 0xAA);
    private static readonly Color DarkSecondaryColor = Color.FromArgb(255, 0x38, 0xBD, 0xF8);
    private static readonly Color DarkWarningColor = Color.FromArgb(255, 0xFF, 0xB3, 0x00);
    private static readonly Color DarkDangerColor = Color.FromArgb(255, 0xFF, 0x6B, 0x6B);

    private static readonly Color LightPrimaryColor = Color.FromArgb(255, 0x00, 0x7A, 0x63);
    private static readonly Color LightSecondaryColor = Color.FromArgb(255, 0x03, 0x69, 0xA1);
    private static readonly Color LightWarningColor = Color.FromArgb(255, 0xB4, 0x53, 0x09);
    private static readonly Color LightDangerColor = Color.FromArgb(255, 0xDC, 0x26, 0x26);

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(RadialGauge), new PropertyMetadata(0.0, OnValueChanged));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(RadialGauge), new PropertyMetadata(100.0, OnMaximumChanged));

    public static readonly DependencyProperty UnitProperty =
        DependencyProperty.Register(nameof(Unit), typeof(string), typeof(RadialGauge), new PropertyMetadata("W", OnUnitChanged));

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(RadialGauge), new PropertyMetadata(string.Empty, OnTitleChanged));

    public static readonly DependencyProperty SubtitleProperty =
        DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(RadialGauge), new PropertyMetadata(string.Empty, OnSubtitleChanged));

    public static readonly DependencyProperty ConfidenceTagProperty =
        DependencyProperty.Register(nameof(ConfidenceTag), typeof(string), typeof(RadialGauge), new PropertyMetadata(string.Empty, OnConfidenceTagChanged));

    public static readonly DependencyProperty InfoTitleProperty =
        DependencyProperty.Register(nameof(InfoTitle), typeof(string), typeof(RadialGauge), new PropertyMetadata(string.Empty, OnInfoTitleChanged));

    public static readonly DependencyProperty InfoTextProperty =
        DependencyProperty.Register(nameof(InfoText), typeof(string), typeof(RadialGauge), new PropertyMetadata(string.Empty, OnInfoTextChanged));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public string Unit
    {
        get => (string)GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public string ConfidenceTag
    {
        get => (string)GetValue(ConfidenceTagProperty);
        set => SetValue(ConfidenceTagProperty, value);
    }

    public string InfoTitle
    {
        get => (string)GetValue(InfoTitleProperty);
        set => SetValue(InfoTitleProperty, value);
    }

    public string InfoText
    {
        get => (string)GetValue(InfoTextProperty);
        set => SetValue(InfoTextProperty, value);
    }

    public RadialGauge()
    {
        this.InitializeComponent();
        this.Loaded += (s, e) =>
        {
            if (TitleTextBlock != null) TitleTextBlock.Text = Title ?? string.Empty;
            if (SubtitleTextBlock != null) SubtitleTextBlock.Text = Subtitle ?? string.Empty;
            if (UnitTextBlock != null && !string.IsNullOrEmpty(Unit)) UnitTextBlock.Text = Unit;
            if (GaugeInfoHint != null)
            {
                GaugeInfoHint.Title = InfoTitle ?? string.Empty;
                GaugeInfoHint.Text = InfoText ?? string.Empty;
            }
            UpdateConfidenceVisual(ConfidenceTag);
            UpdateDisplay();
        };
        this.ActualThemeChanged += (s, e) =>
        {
            UpdateConfidenceVisual(ConfidenceTag);
            UpdateDisplay();
        };
    }

    private Brush ResolveThemeBrush(string resourceKey, Color darkFallback, Color lightFallback)
    {
        bool isLight = this.ActualTheme == ElementTheme.Light;
        string themeKey = isLight ? "Light" : "Dark";

        if (Application.Current?.Resources?.ThemeDictionaries != null &&
            Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out var dictObj) &&
            dictObj is ResourceDictionary themeDict &&
            themeDict.TryGetValue(resourceKey, out var brushObj) &&
            brushObj is Brush themeBrush)
        {
            return themeBrush;
        }

        return new SolidColorBrush(isLight ? lightFallback : darkFallback);
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RadialGauge gauge && gauge.GaugeRing != null)
        {
            gauge.UpdateDisplay();
        }
    }

    private static void OnMaximumChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RadialGauge gauge && gauge.GaugeRing != null)
        {
            gauge.UpdateDisplay();
        }
    }

    private static void OnUnitChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RadialGauge gauge && e.NewValue is string unit && gauge.UnitTextBlock != null)
        {
            gauge.UnitTextBlock.Text = unit;
            gauge.UpdateDisplay();
        }
    }

    private void UpdateDisplay()
    {
        if (GaugeRing == null || ValueTextBlock == null || UnitTextBlock == null) return;

        double max = double.IsFinite(Maximum) && Maximum > 0 ? Maximum : 100.0;
        double safeVal = !double.IsFinite(Value) ? 0.0 : Math.Max(0.0, Value);
        double pct = Math.Clamp((safeVal / max) * 100.0, 0.0, 100.0);
        GaugeRing.Value = pct;

        if (Unit == "%")
        {
            ValueTextBlock.Text = $"{safeVal:F0}";
            UnitTextBlock.Text = "%";
        }
        else
        {
            ValueTextBlock.Text = safeVal >= 100 ? $"{safeVal:F0}" : $"{safeVal:F1}";
            UnitTextBlock.Text = Unit;
        }

        if (pct >= 85.0)
        {
            GaugeRing.Foreground = ResolveThemeBrush("PulseDangerBrush", DarkDangerColor, LightDangerColor);
        }
        else if (pct >= 60.0)
        {
            GaugeRing.Foreground = ResolveThemeBrush("PulseWarningBrush", DarkWarningColor, LightWarningColor);
        }
        else
        {
            GaugeRing.Foreground = ResolveThemeBrush("PulseAccentPrimaryBrush", DarkPrimaryColor, LightPrimaryColor);
        }
    }

    private static void OnTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RadialGauge gauge && e.NewValue is string title && gauge.TitleTextBlock != null)
        {
            gauge.TitleTextBlock.Text = title;
        }
    }

    private static void OnSubtitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RadialGauge gauge && e.NewValue is string subtitle && gauge.SubtitleTextBlock != null)
        {
            gauge.SubtitleTextBlock.Text = subtitle;
        }
    }

    private static void OnConfidenceTagChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RadialGauge gauge)
        {
            gauge.UpdateConfidenceVisual(e.NewValue as string);
        }
    }

    private static void OnInfoTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RadialGauge gauge && gauge.GaugeInfoHint != null)
        {
            gauge.GaugeInfoHint.Title = e.NewValue as string ?? string.Empty;
        }
    }

    private static void OnInfoTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RadialGauge gauge && gauge.GaugeInfoHint != null)
        {
            gauge.GaugeInfoHint.Text = e.NewValue as string ?? string.Empty;
        }
    }

    private void UpdateConfidenceVisual(string? tag)
    {
        if (ConfidenceTextBlock == null || ConfidenceBadge == null) return;

        if (string.IsNullOrWhiteSpace(tag))
        {
            ConfidenceTextBlock.Text = string.Empty;
            ConfidenceBadge.Visibility = Visibility.Collapsed;
            ToolTipService.SetToolTip(ConfidenceBadge, null);
            return;
        }

        ConfidenceTextBlock.Text = tag;
        ConfidenceBadge.Visibility = Visibility.Visible;

        string provenanceTip = tag switch
        {
            var t when t.Contains("RAPL", StringComparison.OrdinalIgnoreCase) =>
                "Direct hardware energy counter read from CPU Running Average Power Limit (RAPL) registers via Windows EMI / MSR.",
            var t when t.Contains("Calibrated", StringComparison.OrdinalIgnoreCase) =>
                "Wall power scaled and offset using your external power meter or battery shunt calibration curve.",
            var t when t.Contains("Measured Rails", StringComparison.OrdinalIgnoreCase) =>
                "Total DC rails (physically metered CPU + GPU + modeled board/drives) divided by live 80 PLUS PSU conversion efficiency.",
            var t when t.Contains("Measured", StringComparison.OrdinalIgnoreCase) =>
                "Direct hardware power sensor reading from the device's on-board power shunt (NVML / ADL / telemetry).",
            var t when t.Contains("Dynamic Model", StringComparison.OrdinalIgnoreCase) =>
                "Modeled from your configured fans, drives, RAM modules, chipset/VRM draw, and live disk/memory I/O activity.",
            _ =>
                "Estimated from system utilization curves and configured hardware profile when direct hardware rails are unavailable."
        };
        ToolTipService.SetToolTip(ConfidenceBadge, provenanceTip);

        if (tag.Contains("Calibrated", StringComparison.OrdinalIgnoreCase) ||
            (tag.Contains("Measured", StringComparison.OrdinalIgnoreCase) && !tag.Contains("Derived", StringComparison.OrdinalIgnoreCase)))
        {
            ConfidenceTextBlock.Foreground = ResolveThemeBrush("PulseAccentPrimaryBrush", DarkPrimaryColor, LightPrimaryColor);
        }
        else if (tag.Contains("Measured Rails", StringComparison.OrdinalIgnoreCase))
        {
            ConfidenceTextBlock.Foreground = ResolveThemeBrush("PulseAccentSecondaryBrush", DarkSecondaryColor, LightSecondaryColor);
        }
        else
        {
            ConfidenceTextBlock.Foreground = ResolveThemeBrush("PulseWarningBrush", DarkWarningColor, LightWarningColor);
        }
    }
}
