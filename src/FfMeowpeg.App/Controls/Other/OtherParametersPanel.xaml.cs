using System.Collections.Generic;
using FfMeowpeg.App.ViewModels.Pages.Other;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace FfMeowpeg.App.Controls.Other;

public sealed partial class OtherParametersPanel : UserControl
{
    public OtherParametersPanel()
    {
        InitializeComponent();
    }

    private OtherPageViewModel? ViewModel => DataContext as OtherPageViewModel;

    private async void OnPickFiles(object sender, RoutedEventArgs e)
    {
        var viewModel = ViewModel;
        if (viewModel is null)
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

            var picker = new FileOpenPicker
            {
                ViewMode = PickerViewMode.List,
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            };
            foreach (var filter in viewModel.CurrentFileTypeFilters)
            {
                picker.FileTypeFilter.Add(filter);
            }

            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
            var files = await picker.PickMultipleFilesAsync();
            var paths = files
                .Select(file => file.Path)
                .Where(path => !string.IsNullOrEmpty(path))
                .ToList();
            if (paths.Count > 0)
            {
                viewModel.AddFilesForOperation(paths);
            }
        }
        catch (Exception exception)
        {
            viewModel.ShowError(InfoBarSeverity.Error, "选择文件失败", exception.Message);
        }
    }

    private async void OnPickFolder(object sender, RoutedEventArgs e)
    {
        var viewModel = ViewModel;
        if (viewModel is null)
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
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null)
            {
                return;
            }

            var paths = await EnumerateFilesAsync(folder);
            if (paths.Count == 0)
            {
                viewModel.ShowError(InfoBarSeverity.Warning, "文件夹为空", "所选文件夹里没有文件。");
                return;
            }

            viewModel.AddFilesForOperation(paths);
        }
        catch (Exception exception)
        {
            viewModel.ShowError(InfoBarSeverity.Error, "选择文件夹失败", exception.Message);
        }
    }

    private async void OnBrowseOutputDirectory(object sender, RoutedEventArgs e)
    {
        var viewModel = ViewModel;
        if (viewModel is null)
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
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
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

    private static async Task<List<string>> EnumerateFilesAsync(StorageFolder folder)
    {
        var paths = new List<string>();
        foreach (var file in await folder.GetFilesAsync())
        {
            if (!string.IsNullOrEmpty(file.Path))
            {
                paths.Add(file.Path);
            }
        }

        foreach (var child in await folder.GetFoldersAsync())
        {
            paths.AddRange(await EnumerateFilesAsync(child));
        }

        return paths;
    }
}
