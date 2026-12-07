using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using WrenoneWatts.ViewModels;

namespace WrenoneWatts.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; }

    public SettingsPage()
    {
        ViewModel = App.Services.GetRequiredService<SettingsViewModel>();
        this.InitializeComponent();
        this.Loaded += (_, _) =>
        {
            if (ThemeRadioButtons.SelectedIndex != ViewModel.SelectedThemeIndex)
            {
                ThemeRadioButtons.SelectedIndex = ViewModel.SelectedThemeIndex;
            }
        };
    }

    public void ScrollToTariffSection()
    {
        SettingsScrollViewer?.ChangeView(null, 320, null, true);
    }
}
