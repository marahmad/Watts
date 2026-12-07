using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using WrenoneWatts.ViewModels;

namespace WrenoneWatts.Views;

public sealed partial class DiskPage : Page
{
    public DiskViewModel ViewModel { get; }

    public DiskPage()
    {
        ViewModel = App.Services.GetRequiredService<DiskViewModel>();
        this.InitializeComponent();
    }
}
