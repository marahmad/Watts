using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Watts.ViewModels;

namespace Watts.Views;

public sealed partial class ProcessesPage : Page
{
    public ProcessesViewModel ViewModel { get; }

    public ProcessesPage()
    {
        ViewModel = App.Services.GetRequiredService<ProcessesViewModel>();
        this.InitializeComponent();
    }
}
