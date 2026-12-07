using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using WrenoneWatts.ViewModels;

namespace WrenoneWatts.Views;

public sealed partial class GpuPage : Page
{
    public GpuViewModel ViewModel { get; }

    public GpuPage()
    {
        ViewModel = App.Services.GetRequiredService<GpuViewModel>();
        this.InitializeComponent();
    }
}
