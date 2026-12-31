using FfMeowpeg.App.ViewModels.Pages.Other;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace FfMeowpeg.App.Views;

public sealed partial class ToolboxPage : Page
{
    public ToolboxPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        DataContext = (ToolboxViewModel)e.Parameter;
    }

    private void OnToolClick(object sender, RoutedEventArgs e)
    {
        // ItemsRepeater can supply the item to x:Bind without setting the button's DataContext.
        if (sender is Button { Tag: OtherPageViewModel workspace })
        {
            Frame.Navigate(typeof(OtherPage), workspace, new DrillInNavigationTransitionInfo());
        }
    }
}
