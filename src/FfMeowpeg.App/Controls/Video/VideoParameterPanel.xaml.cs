using FfMeowpeg.App.ViewModels.Pages.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace FfMeowpeg.App.Controls.Video;

public sealed partial class VideoParameterPanel : UserControl
{
    public VideoParameterPanel()
    {
        InitializeComponent();
    }

    private async void OnBrowseOutputDirectory(object sender, RoutedEventArgs e)
    {
        if (DataContext is not VideoPageViewModel viewModel)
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
                viewModel.SetOutputDirectory(folder.Path);
            }
        }
        catch (Exception exception)
        {
            viewModel.ReportError($"选择目录失败：{exception.Message}");
        }
    }

    private void OnCopyCommandPreview(object sender, RoutedEventArgs e)
    {
        if (DataContext is not VideoPageViewModel viewModel)
        {
            return;
        }

        try
        {
            var package = new DataPackage();
            package.SetText(viewModel.CommandPreview);
            Clipboard.SetContent(package);
            viewModel.ReportInfo("命令已复制到剪贴板。");
        }
        catch (Exception exception)
        {
            viewModel.ReportError($"复制失败：{exception.Message}");
        }
    }
}
