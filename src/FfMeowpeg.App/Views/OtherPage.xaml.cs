using FfMeowpeg.App.ViewModels.Pages.Other;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace FfMeowpeg.App.Views;

public sealed partial class OtherPage : Page
{
    public OtherPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var workspace = (OtherPageViewModel)e.Parameter;
        DataContext = workspace;
        ToolNavigation.Visibility = workspace.SelectedOperation.Operation == OtherOperation.Subtitle
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => ReturnToToolbox();

    internal void ReturnToToolbox()
    {
        if (Frame.CanGoBack && Frame.BackStack[^1].SourcePageType == typeof(ToolboxPage))
        {
            Frame.GoBack(new EntranceNavigationTransitionInfo());
        }
    }
}
