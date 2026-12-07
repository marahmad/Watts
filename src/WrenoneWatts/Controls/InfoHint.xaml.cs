using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace WrenoneWatts.Controls;

public sealed partial class InfoHint : UserControl
{
    private static readonly Color DarkAccentColor = Color.FromArgb(255, 0x00, 0xD4, 0xAA);
    private static readonly Color LightAccentColor = Color.FromArgb(255, 0x00, 0x7A, 0x63);
    private static readonly Color DarkRestColor = Color.FromArgb(255, 0xB8, 0xB8, 0xB8);
    private static readonly Color LightRestColor = Color.FromArgb(255, 0x61, 0x61, 0x61);

    private bool _isHovered;

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(InfoHint), new PropertyMetadata(string.Empty, OnContentChanged));

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(InfoHint), new PropertyMetadata(string.Empty, OnContentChanged));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public InfoHint()
    {
        this.InitializeComponent();
        this.Loaded += (_, _) =>
        {
            UpdateTooltip();
            UpdateIconVisual();
        };
        this.ActualThemeChanged += (_, _) => UpdateIconVisual();
    }

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is InfoHint hint)
        {
            hint.UpdateTooltip();
        }
    }

    private void UpdateTooltip()
    {
        if (HitTarget == null) return;

        bool hasTitle = !string.IsNullOrWhiteSpace(Title);
        bool hasText = !string.IsNullOrWhiteSpace(Text);

        if (!hasTitle && !hasText)
        {
            HitTarget.Visibility = Visibility.Collapsed;
            ToolTipService.SetToolTip(HitTarget, null);
            return;
        }

        HitTarget.Visibility = Visibility.Visible;

        var panel = new StackPanel { Spacing = 3 };
        if (hasTitle)
        {
            panel.Children.Add(new TextBlock
            {
                Text = Title,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap
            });
        }
        if (hasText)
        {
            panel.Children.Add(new TextBlock
            {
                Text = Text,
                FontSize = 12,
                Opacity = 0.9,
                TextWrapping = TextWrapping.Wrap
            });
        }

        ToolTipService.SetToolTip(HitTarget, new ToolTip
        {
            MaxWidth = 340,
            Content = panel
        });
        AutomationProperties.SetName(HitTarget, hasTitle ? Title : Text);
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = true;
        UpdateIconVisual();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = false;
        UpdateIconVisual();
    }

    private void UpdateIconVisual()
    {
        if (GlyphIcon == null) return;

        if (_isHovered)
        {
            GlyphIcon.Opacity = 1.0;
            GlyphIcon.Foreground = ResolveThemeBrush("PulseAccentPrimaryBrush", DarkAccentColor, LightAccentColor);
        }
        else
        {
            GlyphIcon.Opacity = 0.76;
            GlyphIcon.Foreground = ResolveThemeBrush("TextFillColorSecondaryBrush", DarkRestColor, LightRestColor);
        }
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

        if (Application.Current?.Resources != null &&
            Application.Current.Resources.TryGetValue(resourceKey, out var appObj) &&
            appObj is Brush appBrush)
        {
            return appBrush;
        }

        return new SolidColorBrush(isLight ? lightFallback : darkFallback);
    }
}
