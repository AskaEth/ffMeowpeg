using FfMeowpeg.App.ViewModels.Pages;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace FfMeowpeg.App.Views;

public sealed partial class ImagePage : Page
{
    public ImagePage()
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
