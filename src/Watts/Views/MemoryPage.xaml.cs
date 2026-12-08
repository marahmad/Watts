using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Watts.ViewModels;

namespace Watts.Views;

public sealed partial class MemoryPage : Page
{
    public MemoryViewModel ViewModel { get; }

    public MemoryPage()
    {
        ViewModel = App.Services.GetRequiredService<MemoryViewModel>();
        this.InitializeComponent();
    }
}
