using FfMeowpeg.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace FfMeowpeg.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (e.Parameter is SettingsViewModel viewModel)
        {
            DataContext = viewModel;
        }
    }

    private async void OnBrowseOutputDirectory(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel)
        {
            return;
        }

        try
        {
            var window = App.MainWindowInstance;
            if (window is null)
            {
                viewModel.ReportError("窗口尚未就绪。");
                return;
            }

            var picker = new FolderPicker();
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
            viewModel.ReportError($"选择目录失败：{exception.Message}");
        }
    }

    private async void OnBrowseFfmpeg(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel)
        {
            return;
        }

        try
        {
            var window = App.MainWindowInstance;
            if (window is null)
            {
                viewModel.ReportError("窗口尚未就绪。");
                return;
            }

            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".exe");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));

            var file = await picker.PickSingleFileAsync();
            if (file is not null)
            {
                viewModel.FfmpegPath = file.Path;
                viewModel.CommitFfmpegPath();
            }
        }
        catch (Exception exception)
        {
            viewModel.ReportError($"选择 ffmpeg 失败：{exception.Message}");
        }
    }

    private void OnFfmpegPathLostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel viewModel)
        {
            viewModel.CommitFfmpegPath();
        }
    }
}
