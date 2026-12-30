using FfMeowpeg.App.ViewModels.Pages.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace FfMeowpeg.App.Controls.Audio;

public sealed partial class AudioParametersPanel : UserControl
{
    public AudioParametersPanel()
    {
        InitializeComponent();
    }

    private async void OnBrowseOutputDirectory(object sender, RoutedEventArgs e)
    {
        if (DataContext is not AudioPageViewModel viewModel)
        {
            return;
        }

        try
        {
            var window = App.MainWindowInstance;
            if (window is null)
            {
                viewModel.ShowError(InfoBarSeverity.Warning, "窗口尚未就绪", "请稍后再试。");
                return;
            }

            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.MusicLibrary,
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
            viewModel.ShowError(InfoBarSeverity.Error, "选择目录失败", exception.Message);
        }
    }
}
