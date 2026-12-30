using FfMeowpeg.App.ViewModels.Pages.Image;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace FfMeowpeg.App.Controls.Image;

public sealed partial class ImageParameterPanel : UserControl
{
    public ImageParameterPanel()
    {
        InitializeComponent();
    }

    private void OnPanelMessageClosed(InfoBar sender, object args)
    {
        if (DataContext is ImagePageViewModel viewModel)
        {
            viewModel.IsPanelMessageOpen = false;
        }
    }

    private async void OnPickOutputFolder(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ImagePageViewModel viewModel)
        {
            return;
        }

        var window = App.MainWindowInstance;
        if (window is null)
        {
            return;
        }

        try
        {
            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
            };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));

            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                viewModel.OutputDirectory = folder.Path;
            }
        }
        catch (Exception exception)
        {
            viewModel.PanelMessageTitle = "无法选择文件夹";
            viewModel.PanelMessage = exception.Message;
            viewModel.PanelMessageSeverity = InfoBarSeverity.Error;
            viewModel.IsPanelMessageOpen = true;
        }
    }
}
