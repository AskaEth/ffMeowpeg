using FfMeowpeg.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace FfMeowpeg.App.Controls;

public sealed partial class GlobalProgressBar : UserControl
{
    public GlobalProgressBar()
    {
        InitializeComponent();
    }

    private void OnToggleDetails(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.IsProgressExpanded = !viewModel.IsProgressExpanded;
        }
    }

    private void OnSlotTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SlotItemViewModel slot }
            && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.SelectSlot(slot);
        }
    }
}
