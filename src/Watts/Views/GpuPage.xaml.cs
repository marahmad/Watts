using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Watts.ViewModels;

namespace Watts.Views;

public sealed partial class GpuPage : Page
{
    public GpuViewModel ViewModel { get; }

    public GpuPage()
    {
        ViewModel = App.Services.GetRequiredService<GpuViewModel>();
        this.InitializeComponent();
    }
}
