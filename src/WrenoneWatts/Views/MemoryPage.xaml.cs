using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using WrenoneWatts.ViewModels;

namespace WrenoneWatts.Views;

public sealed partial class MemoryPage : Page
{
    public MemoryViewModel ViewModel { get; }

    public MemoryPage()
    {
        ViewModel = App.Services.GetRequiredService<MemoryViewModel>();
        this.InitializeComponent();
    }
}
