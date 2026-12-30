using FfMeowpeg.App.ViewModels.Pages;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace FfMeowpeg.App.Views;

public sealed partial class AudioPage : Page
{
    public AudioPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (e.Parameter is MediaPageViewModelBase viewModel)
        {
            DataContext = viewModel;
        }
    }
}
