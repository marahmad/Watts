using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using WrenoneWatts.ViewModels;

namespace WrenoneWatts.Views;

public sealed partial class CpuPage : Page
{
    public CpuViewModel ViewModel { get; }

    public CpuPage()
    {
        ViewModel = App.Services.GetRequiredService<CpuViewModel>();
        this.InitializeComponent();
    }
}
