using System.ComponentModel;
using System.Security;
using System.Text;
using FfMeowpeg.App.ViewModels.Pages;
using FfMeowpeg.App.ViewModels.Pages.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;
using FileAttributes = System.IO.FileAttributes;

namespace FfMeowpeg.App.Views;

public sealed partial class VideoPage : Page
{
    private const int FolderFileLimit = 50000;
    private const int ImportBatchSize = 500;
    private const int ScanProgressInterval = 500;
    private const int SupportedTypeSampleSize = 6;
    private const double CollapsedParameterWidth = 340;
    private const double WorkspaceColumnSpacing = 16;

    private static readonly IReadOnlySet<string> acceptedExtensions =
        new HashSet<string>(MediaExtensions.Video, StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? importCancellation;
    private bool isImporting;
    private int importGeneration;
    private MediaPageViewModelBase? parameterPaneViewModel;

    public VideoPage()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (e.Parameter is VideoPageViewModel viewModel)
        {
            DataContext = viewModel;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        importCancellation?.Cancel();
        SubscribeToViewModel(null);
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => SubscribeToViewModel(DataContext as MediaPageViewModelBase);

    private void OnDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args) =>
        SubscribeToViewModel(args.NewValue as MediaPageViewModelBase);

    private void SubscribeToViewModel(MediaPageViewModelBase? viewModel)
    {
        if (ReferenceEquals(parameterPaneViewModel, viewModel))
        {
            ApplyParameterPaneLayout(viewModel);
            return;
        }

        if (parameterPaneViewModel is not null)
        {
            parameterPaneViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        parameterPaneViewModel = viewModel;

        if (viewModel is not null)
        {
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        ApplyParameterPaneLayout(viewModel);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MediaPageViewModelBase.IsParameterPaneExpanded))
        {
            ApplyParameterPaneLayout(parameterPaneViewModel);
        }
    }

    private void ApplyParameterPaneLayout(MediaPageViewModelBase? viewModel)
    {
        var expanded = viewModel?.IsParameterPaneExpanded == true;

        WorkspaceGrid.ColumnSpacing = expanded ? 0 : WorkspaceColumnSpacing;
        WorkspaceGrid.ColumnDefinitions[0].Width = expanded
            ? new GridLength(0)
            : new GridLength(1, GridUnitType.Star);
        WorkspaceGrid.ColumnDefinitions[1].Width = expanded
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(CollapsedParameterWidth);
        ListRegion.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnFileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is VideoPageViewModel viewModel && sender is ListView list)
        {
            viewModel.SelectedFile = list.SelectedItem as VideoFileItem;
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (DataContext is not VideoPageViewModel viewModel)
        {
            return;
        }

        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "添加到列表";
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
        if (DataContext is VideoPageViewModel viewModel)
        {
            viewModel.SetDropActive(false);
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (DataContext is not VideoPageViewModel viewModel)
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
            viewModel.ShowError($"拖放失败：{exception.Message}");
        }
    }

    private async void OnPickFiles(object sender, RoutedEventArgs e)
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
                viewModel.ShowError("窗口尚未就绪。");
                return;
            }

            var picker = new FileOpenPicker
            {
                ViewMode = PickerViewMode.List,
                SuggestedStartLocation = PickerLocationId.VideosLibrary,
            };
            foreach (var extension in MediaExtensions.Video)
            {
                picker.FileTypeFilter.Add($".{extension}");
            }

            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));

            var files = await picker.PickMultipleFilesAsync();
            var paths = files
                .Select(file => file.Path)
                .Where(path => !string.IsNullOrEmpty(path) && IsAccepted(path))
                .ToList();

            if (paths.Count == 0)
            {
                return;
            }

            viewModel.AddVideos(paths);
        }
        catch (Exception exception)
        {
            viewModel.ShowError($"选择文件失败：{exception.Message}");
        }
    }

    private async void OnPickFolder(object sender, RoutedEventArgs e)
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
                viewModel.ShowError("窗口尚未就绪。");
                return;
            }

            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.VideosLibrary,
            };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));

            var folder = await picker.PickSingleFolderAsync();
            if (folder is null || string.IsNullOrEmpty(folder.Path))
            {
                return;
            }

            await ImportFoldersAsync(viewModel, [folder.Path], [], 0);
        }
        catch (Exception exception)
        {
            viewModel.ShowError($"选择文件夹失败：{exception.Message}");
        }
    }

    private async Task ImportAsync(VideoPageViewModel viewModel, IReadOnlyList<IStorageItem> items)
    {
        var files = new List<string>();
        var folders = new List<string>();
        var skippedFiles = 0;

        foreach (var item in items)
        {
            switch (item)
            {
                case StorageFile file when !string.IsNullOrEmpty(file.Path):
                    if (IsAccepted(file.Path))
                    {
                        files.Add(file.Path);
                    }
                    else
                    {
                        skippedFiles++;
                    }

                    break;

                case StorageFolder folder when !string.IsNullOrEmpty(folder.Path):
                    folders.Add(folder.Path);
                    break;

                default:
                    skippedFiles++;
                    break;
            }
        }

        if (folders.Count == 0)
        {
            ImportFiles(viewModel, files, skippedFiles);
            return;
        }

        await ImportFoldersAsync(viewModel, folders, files, skippedFiles);
    }

    private static void ImportFiles(VideoPageViewModel viewModel, IReadOnlyList<string> files, int skipped)
    {
        if (files.Count == 0)
        {
            viewModel.ShowError(skipped > 0
                ? $"该页仅支持 {FormatSupportedSample()} 等视频文件，已跳过 {skipped} 个不支持的文件。"
                : "拖放的内容中没有可导入的文件。");
            return;
        }

        var added = viewModel.AddVideos(files);
        if (skipped > 0)
        {
            viewModel.StatusMessage = $"已添加 {added} 个视频，跳过 {skipped} 个其他文件。";
        }
    }

    private async Task ImportFoldersAsync(
        VideoPageViewModel viewModel,
        IReadOnlyList<string> folders,
        IReadOnlyList<string> directFiles,
        int skippedDirectFiles)
    {
        if (isImporting)
        {
            viewModel.StatusMessage = "正在导入上一个文件夹，请稍候…";
            return;
        }

        var cancellation = new CancellationTokenSource();
        importCancellation = cancellation;
        isImporting = true;
        var generation = ++importGeneration;

        try
        {
            var dispatcher = DispatcherQueue;
            viewModel.StatusMessage = "正在扫描文件夹…";

            var scan = await Task.Run(
                () => ScanFolders(
                    folders,
                    acceptedExtensions,
                    (scanned, found) => dispatcher.TryEnqueue(() =>
                    {
                        if (generation == importGeneration)
                        {
                            viewModel.StatusMessage =
                                $"正在扫描文件夹… 已扫描 {scanned} 个文件，找到 {found} 个视频";
                        }
                    }),
                    cancellation.Token),
                cancellation.Token);

            var candidates = new List<string>(directFiles.Count + scan.Files.Count);
            candidates.AddRange(directFiles);
            candidates.AddRange(scan.Files);

            var added = 0;
            for (var offset = 0; offset < candidates.Count; offset += ImportBatchSize)
            {
                cancellation.Token.ThrowIfCancellationRequested();

                var count = Math.Min(ImportBatchSize, candidates.Count - offset);
                added += viewModel.AddVideos(candidates.GetRange(offset, count));
                viewModel.StatusMessage = $"正在导入… 已添加 {added} 个视频";
                await Task.Yield();
            }

            viewModel.StatusMessage = BuildFolderSummary(added, candidates.Count, skippedDirectFiles, scan);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            isImporting = false;
            importGeneration++;
            importCancellation = null;
            cancellation.Dispose();
        }
    }

    private static FolderScanResult ScanFolders(
        IReadOnlyList<string> roots,
        IReadOnlySet<string> accepted,
        Action<int, int> onProgress,
        CancellationToken cancellationToken)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        var scannedFiles = 0;
        var skippedFiles = 0;
        var skippedDirectories = 0;
        var limitReached = false;

        for (var index = roots.Count - 1; index >= 0; index--)
        {
            pending.Push(roots[index]);
        }

        while (pending.Count > 0 && !limitReached)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();

            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    FileAttributes attributes;
                    try
                    {
                        attributes = File.GetAttributes(entry);
                    }
                    catch (Exception exception) when (IsAccessFailure(exception))
                    {
                        continue;
                    }

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        // A junction or symlink could loop forever or leave the selected tree.
                        if ((attributes & FileAttributes.ReparsePoint) == 0)
                        {
                            pending.Push(entry);
                        }

                        continue;
                    }

                    scannedFiles++;
                    if (scannedFiles % ScanProgressInterval == 0)
                    {
                        onProgress(scannedFiles, files.Count);
                    }

                    if (!IsAccepted(entry, accepted))
                    {
                        skippedFiles++;
                        continue;
                    }

                    if (files.Count >= FolderFileLimit)
                    {
                        limitReached = true;
                        break;
                    }

                    if (seen.Add(entry))
                    {
                        files.Add(entry);
                    }
                }
            }
            catch (Exception exception) when (IsAccessFailure(exception))
            {
                skippedDirectories++;
            }
        }

        onProgress(scannedFiles, files.Count);
        return new FolderScanResult(files, scannedFiles, skippedFiles, skippedDirectories, limitReached);
    }

    private static string BuildFolderSummary(
        int added,
        int candidateCount,
        int skippedDirectFiles,
        FolderScanResult scan)
    {
        var skippedOthers = skippedDirectFiles + scan.SkippedFiles;
        var duplicates = candidateCount - added;

        if (added == 0)
        {
            if (candidateCount > 0)
            {
                var duplicateText = $"所选文件夹中的 {candidateCount} 个视频已在列表中，未重复添加";
                if (skippedOthers > 0)
                {
                    duplicateText += $"，另有 {skippedOthers} 个其他文件被跳过";
                }

                if (scan.LimitReached)
                {
                    duplicateText += $"，已达到 {FolderFileLimit} 个文件上限";
                }

                return duplicateText + "。";
            }

            if (scan.SkippedDirectories > 0 && scan.ScannedFiles == 0)
            {
                return $"无法读取所选文件夹：{scan.SkippedDirectories} 个目录无访问权限。";
            }

            var notes = new List<string>();
            if (skippedOthers > 0)
            {
                notes.Add($"跳过 {skippedOthers} 个其他文件");
            }

            if (scan.SkippedDirectories > 0)
            {
                notes.Add($"{scan.SkippedDirectories} 个目录无访问权限");
            }

            var detail = notes.Count > 0 ? $"，{string.Join("，", notes)}" : string.Empty;
            return $"文件夹中没有视频文件（支持 {FormatSupportedSample()} 等）{detail}。";
        }

        var message = new StringBuilder($"已添加 {added} 个视频");
        if (skippedOthers > 0)
        {
            message.Append($"，跳过 {skippedOthers} 个其他文件");
        }

        if (scan.SkippedDirectories > 0)
        {
            message.Append($"，{scan.SkippedDirectories} 个目录无访问权限已跳过");
        }

        if (duplicates > 0)
        {
            message.Append($"，{duplicates} 个重复文件已忽略");
        }

        if (scan.LimitReached)
        {
            message.Append($"，已达到 {FolderFileLimit} 个文件上限，其余未扫描");
        }

        message.Append('。');
        return message.ToString();
    }

    private static string FormatSupportedSample() =>
        string.Join("、", MediaExtensions.Video.Take(SupportedTypeSampleSize));

    private static bool IsAccepted(string path) => IsAccepted(path, acceptedExtensions);

    private static bool IsAccepted(string path, IReadOnlySet<string> accepted)
    {
        var extension = Path.GetExtension(path);
        return extension.Length > 1 && accepted.Contains(extension[1..]);
    }

    private static bool IsAccessFailure(Exception exception) =>
        exception is UnauthorizedAccessException or IOException or SecurityException;

    private sealed record FolderScanResult(
        IReadOnlyList<string> Files,
        int ScannedFiles,
        int SkippedFiles,
        int SkippedDirectories,
        bool LimitReached);
}
