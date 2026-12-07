using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using WrenoneWatts.ViewModels;

namespace WrenoneWatts.Views;

public sealed partial class DashboardPage : Page
{
    private bool _isDialogOpen;

    public DashboardViewModel ViewModel { get; }

    public DashboardPage()
    {
        ViewModel = App.Services.GetRequiredService<DashboardViewModel>();
        this.InitializeComponent();
    }

    private async void CalibrateButton_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_isDialogOpen || this.XamlRoot == null) return;
        _isDialogOpen = true;
        try
        {
            var powerService = App.Services.GetRequiredService<WrenoneWatts.Services.Interfaces.IPowerService>();
            var dbService = App.Services.GetRequiredService<WrenoneWatts.Services.Interfaces.IDatabaseService>();

            var dialog = new CalibrationDialog(powerService, dbService)
            {
                XamlRoot = this.XamlRoot,
                RequestedTheme = this.ActualTheme
            };
            await dialog.ShowAsync();
        }
        finally
        {
            _isDialogOpen = false;
        }
    }
}
