using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Watts.ViewModels;

namespace Watts.Views;

public sealed partial class NetworkPage : Page
{
    public NetworkViewModel ViewModel { get; }

    public NetworkPage()
    {
        ViewModel = App.Services.GetRequiredService<NetworkViewModel>();
        this.InitializeComponent();
    }
}
