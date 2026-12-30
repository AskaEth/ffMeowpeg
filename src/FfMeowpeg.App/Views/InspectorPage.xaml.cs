using FfMeowpeg.App.Controls.Inspector;
using FfMeowpeg.App.ViewModels.Pages;
using FfMeowpeg.App.ViewModels.Pages.Inspector;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace FfMeowpeg.App.Views;

public sealed partial class InspectorPage : Page
{
    private const int ImportBatchSize = 200;

    private static readonly IReadOnlySet<string> acceptedExtensions = BuildAcceptedExtensions();

    private CancellationTokenSource? importCancellation;
    private bool isImporting;

    public InspectorPage()
    {
        InitializeComponent();
        Unloaded += OnUnloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (e.Parameter is InspectorPageViewModel viewModel)
        {
            DataContext = viewModel;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => importCancellation?.Cancel();

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (DataContext is not InspectorPageViewModel viewModel)
        {
            return;
        }

        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "添加到解析列表";
            e.DragUIOverride.IsCaptionVisible = true;
            e.DragUIOverride.IsContentVisible = true;
            viewModel.SetDropActive(true);
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
            viewModel.SetDropActive(false);
        }
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        if (DataContext is InspectorPageViewModel viewModel)
        {
            viewModel.SetDropActive(false);
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (DataContext is not InspectorPageViewModel viewModel)
        {
            return;
        }

        viewModel.SetDropActive(false);

        try
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                return;
            }

            var items = await e.DataView.GetStorageItemsAsync();
            await ImportAsync(viewModel, items);
        }
        catch (Exception exception)
        {
            viewModel.ReportError("拖放失败", exception.Message);
        }
    }

    private async void OnPickFiles(object sender, RoutedEventArgs e)
    {
        if (DataContext is not InspectorPageViewModel viewModel)
        {
            return;
        }

        try
        {
            var window = App.MainWindowInstance;
            if (window is null)
            {
                viewModel.ReportError("选择文件失败", "窗口尚未就绪。");
                return;
            }

            var picker = new FileOpenPicker
            {
                ViewMode = PickerViewMode.List,
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            };
            foreach (var extension in acceptedExtensions.OrderBy(extension => extension, StringComparer.OrdinalIgnoreCase))
            {
                picker.FileTypeFilter.Add($".{extension}");
            }

            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));

            var files = await picker.PickMultipleFilesAsync();
            var paths = files
                .Select(file => file.Path)
                .Where(path => !string.IsNullOrEmpty(path))
                .ToList();
            if (paths.Count == 0)
            {
                return;
            }

            var added = await AddInBatchesAsync(viewModel, paths, CancellationToken.None);
            viewModel.SetStatus(added > 0
                ? $"已添加 {added} 个文件，正在解析…"
                : "所选文件已在列表中。");
        }
        catch (Exception exception)
        {
            viewModel.ReportError("选择文件失败", exception.Message);
        }
    }

    private async void OnPickFolder(object sender, RoutedEventArgs e)
    {
        if (DataContext is not InspectorPageViewModel viewModel)
        {
            return;
        }

        try
        {
            var window = App.MainWindowInstance;
            if (window is null)
            {
                viewModel.ReportError("选择文件夹失败", "窗口尚未就绪。");
                return;
            }

            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));

            var folder = await picker.PickSingleFolderAsync();
            if (folder is null || string.IsNullOrEmpty(folder.Path))
            {
                return;
            }

            await ImportFoldersAsync(viewModel, [folder.Path], 0);
        }
        catch (Exception exception)
        {
            viewModel.ReportError("选择文件夹失败", exception.Message);
        }
    }

    private async Task ImportAsync(InspectorPageViewModel viewModel, IReadOnlyList<IStorageItem> items)
    {
        if (isImporting)
        {
            viewModel.SetStatus("正在导入上一个文件夹，请稍候…");
            return;
        }

        var files = new List<string>();
        var folders = new List<string>();
        foreach (var item in items)
        {
            switch (item)
            {
                case StorageFile file when !string.IsNullOrEmpty(file.Path):
                    files.Add(file.Path);
                    break;

                case StorageFolder folder when !string.IsNullOrEmpty(folder.Path):
                    folders.Add(folder.Path);
                    break;
            }
        }

        var addedDirect = await AddInBatchesAsync(viewModel, files, CancellationToken.None);
        if (folders.Count == 0)
        {
            viewModel.SetStatus(addedDirect > 0
                ? $"已添加 {addedDirect} 个文件，正在解析…"
                : "拖放的内容中没有可导入的文件，或文件已在列表中。");
            return;
        }

        await ImportFoldersAsync(viewModel, folders, addedDirect);
    }

    private async Task ImportFoldersAsync(
        InspectorPageViewModel viewModel,
        IReadOnlyList<string> folders,
        int alreadyAdded)
    {
        var cancellation = new CancellationTokenSource();
        importCancellation = cancellation;
        isImporting = true;
        viewModel.IsImporting = true;

        try
        {
            var dispatcher = DispatcherQueue;
            viewModel.SetStatus("正在扫描文件夹…");

            var scan = await Task.Run(
                () => InspectorFileScanner.Scan(
                    folders,
                    acceptedExtensions,
                    (scanned, found) => dispatcher.TryEnqueue(() =>
                    {
                        if (ReferenceEquals(importCancellation, cancellation))
                        {
                            viewModel.SetStatus($"正在扫描文件夹… 已扫描 {scanned} 个文件，找到 {found} 个");
                        }
                    }),
                    cancellation.Token),
                cancellation.Token);

            var added = await AddInBatchesAsync(viewModel, scan.Files, cancellation.Token);
            viewModel.SetStatus(BuildSummary(alreadyAdded + added, scan));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            viewModel.ReportError("导入失败", exception.Message);
        }
        finally
        {
            isImporting = false;
            viewModel.IsImporting = false;
            viewModel.NotifyImportFinished();
            importCancellation = null;
            cancellation.Dispose();
        }
    }

    private static async Task<int> AddInBatchesAsync(
        InspectorPageViewModel viewModel,
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken)
    {
        var added = 0;
        for (var offset = 0; offset < paths.Count; offset += ImportBatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(ImportBatchSize, paths.Count - offset);
            added += viewModel.AddFiles(paths.Skip(offset).Take(count).ToList());
            await Task.Yield();
        }

        return added;
    }

    private static string BuildSummary(int added, FolderScanResult scan)
    {
        if (added == 0 && scan.ScannedFiles == 0 && scan.SkippedDirectories > 0)
        {
            return $"无法读取所选文件夹：{scan.SkippedDirectories} 个目录无访问权限。";
        }

        var parts = new List<string> { $"已添加 {added} 个文件" };
        if (scan.SkippedUnsupported > 0)
        {
            parts.Add($"跳过 {scan.SkippedUnsupported} 个无法识别的文件");
        }

        if (scan.SkippedDirectories > 0)
        {
            parts.Add($"{scan.SkippedDirectories} 个目录无访问权限");
        }

        if (scan.LimitReached)
        {
            parts.Add($"已达到 {InspectorFileScanner.FileLimit} 个文件上限，其余未扫描");
        }

        if (added == 0)
        {
            parts.Add("没有新增文件（可能已在列表中）");
        }

        return string.Join("；", parts) + "。";
    }

    private async void OnCopyJson(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: InspectionDetailViewModel detail })
        {
            return;
        }

        try
        {
            var package = new DataPackage();
            package.SetText(detail.RawJson);
            Clipboard.SetContent(package);
            Clipboard.Flush();
            detail.CopyStatus = "已复制";
            await Task.Delay(2000);
            detail.CopyStatus = string.Empty;
        }
        catch (Exception exception)
        {
            detail.CopyStatus = $"复制失败：{exception.Message}";
        }
    }

    private static IReadOnlySet<string> BuildAcceptedExtensions()
    {
        var extensions = new HashSet<string>(MediaExtensions.All, StringComparer.OrdinalIgnoreCase);
        extensions.UnionWith(
        [
            "m2ts", "mts", "vob", "ogv", "rm", "rmvb", "asf", "3g2",
            "ape", "wv", "tta", "amr", "ac3", "eac3", "dts", "truehd", "mka", "caf", "au",
            "heic", "heif", "dds", "tga", "exr", "hdr", "dpx",
            "sup", "pgs", "smi", "sami", "ttml", "dfxp", "sbv", "lrc",
        ]);
        return extensions;
    }
}
