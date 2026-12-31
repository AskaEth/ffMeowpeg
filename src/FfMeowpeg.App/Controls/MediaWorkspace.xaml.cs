using System.ComponentModel;
using System.Security;
using System.Text;
using FfMeowpeg.App.ViewModels.Pages;
using FfMeowpeg.App.ViewModels.Pages.Other;
using FfMeowpeg.App.ViewModels.Pages.Video;
using FfMeowpeg.Core.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;
using FileAttributes = System.IO.FileAttributes;

namespace FfMeowpeg.App.Controls;

public sealed partial class MediaWorkspace : UserControl
{
    private const int FolderFileLimit = 50000;
    private const int ImportBatchSize = 500;
    private const int ScanProgressInterval = 500;
    private const double CompactWidth = 800;
    private const double WorkspaceColumnSpacing = 16;

    public static readonly DependencyProperty ParameterContentProperty = DependencyProperty.Register(
        nameof(ParameterContent),
        typeof(object),
        typeof(MediaWorkspace),
        new PropertyMetadata(null));

    public static readonly DependencyProperty PresetOptionsProperty = DependencyProperty.Register(
        nameof(PresetOptions),
        typeof(object),
        typeof(MediaWorkspace),
        new PropertyMetadata(null));

    public object? PresetOptions
    {
        get => GetValue(PresetOptionsProperty);
        set => SetValue(PresetOptionsProperty, value);
    }

    private CancellationTokenSource? importCancellation;
    private bool isImporting;
    private int importGeneration;
    private MediaPageViewModelBase? parameterPaneViewModel;

    public MediaWorkspace()
    {
        InitializeComponent();
        WorkspaceGrid.SizeChanged += (_, _) => ApplyParameterPaneLayout(parameterPaneViewModel);
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public object? ParameterContent
    {
        get => GetValue(ParameterContentProperty);
        set => SetValue(ParameterContentProperty, value);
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

        var width = WorkspaceGrid.ActualWidth;
        var compact = width is > 0 and < CompactWidth;
        var paneWidth = compact ? 0 : Math.Clamp(width * 0.37, 352, 448);
        WorkspaceGrid.ColumnSpacing = expanded || compact ? 0 : WorkspaceColumnSpacing;
        CompactParameters.Visibility = compact && !expanded ? Visibility.Visible : Visibility.Collapsed;
        ParameterRegion.Visibility = compact && !expanded ? Visibility.Collapsed : Visibility.Visible;
        WorkspaceGrid.ColumnDefinitions[0].Width = expanded
            ? new GridLength(0)
            : new GridLength(1, GridUnitType.Star);
        WorkspaceGrid.ColumnDefinitions[1].Width = expanded
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(paneWidth);
        ListRegion.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (DataContext is not MediaPageViewModelBase viewModel)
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
        if (DataContext is MediaPageViewModelBase viewModel)
        {
            viewModel.SetDropActive(false);
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (DataContext is not MediaPageViewModelBase viewModel)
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
            viewModel.ReportError($"拖放失败：{exception.Message}");
        }
    }

    private async void OnPickFiles(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MediaPageViewModelBase viewModel)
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

            var profile = ResolveProfile(viewModel);
            var picker = new FileOpenPicker
            {
                ViewMode = PickerViewMode.List,
                SuggestedStartLocation = viewModel is VideoPageViewModel
                    ? PickerLocationId.VideosLibrary
                    : PickerLocationId.DocumentsLibrary,
            };

            foreach (var filter in profile.PickerFilters)
            {
                picker.FileTypeFilter.Add(filter);
            }

            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));

            var files = await picker.PickMultipleFilesAsync();
            if (files.Count > 0)
            {
                await ImportAsync(viewModel, files);
            }
        }
        catch (Exception exception)
        {
            viewModel.ReportError($"选择文件失败：{exception.Message}");
        }
    }

    private async void OnPickFolder(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MediaPageViewModelBase viewModel)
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

            var picker = new FolderPicker
            {
                SuggestedStartLocation = viewModel is VideoPageViewModel
                    ? PickerLocationId.VideosLibrary
                    : PickerLocationId.DocumentsLibrary,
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
            viewModel.ReportError($"选择文件夹失败：{exception.Message}");
        }
    }

    private async Task ImportAsync(MediaPageViewModelBase viewModel, IReadOnlyList<IStorageItem> items)
    {
        if (isImporting)
        {
            viewModel.StatusMessage = "正在导入文件夹，请稍候…";
            return;
        }

        var profile = ResolveProfile(viewModel);
        var files = new List<string>();
        var folders = new List<string>();
        var skippedFiles = 0;

        foreach (var item in items)
        {
            switch (item)
            {
                case StorageFile file when !string.IsNullOrEmpty(file.Path):
                    if (profile.Accepts(file.Path, fromFolder: false))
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
            ImportFiles(viewModel, profile, files, skippedFiles);
            return;
        }

        await ImportFoldersAsync(viewModel, folders, files, skippedFiles);
    }

    private static void ImportFiles(
        MediaPageViewModelBase viewModel,
        PageProfile profile,
        IReadOnlyList<string> files,
        int skipped)
    {
        if (files.Count == 0)
        {
            viewModel.ReportError(skipped > 0
                ? $"没有符合要求的本地文件。{profile.Hint}"
                : "拖放的内容中没有可导入的文件。");
            return;
        }

        viewModel.IsParameterPaneExpanded = false;
        var added = viewModel.AddFiles(files);
        if (added == 0)
        {
            viewModel.StatusMessage = "所选文件已在列表中。";
        }
        else if (skipped > 0)
        {
            viewModel.StatusMessage = $"已添加 {added} 个文件，跳过 {skipped} 个其他文件。";
        }
    }

    private void SetActionsEnabled(bool enabled)
    {
        ImportActions.IsEnabled = enabled;
        ListActions.IsEnabled = enabled;
        BatchActions.IsEnabled = enabled;
    }

    private async Task ImportFoldersAsync(
        MediaPageViewModelBase viewModel,
        IReadOnlyList<string> folders,
        IReadOnlyList<string> directFiles,
        int skippedDirectFiles)
    {
        if (isImporting)
        {
            viewModel.StatusMessage = "正在导入上一个文件夹，请稍候…";
            return;
        }

        var profile = ResolveProfile(viewModel);
        var cancellation = new CancellationTokenSource();
        importCancellation = cancellation;
        isImporting = true;
        viewModel.IsParameterPaneExpanded = false;
        SetActionsEnabled(false);
        var generation = ++importGeneration;

        try
        {
            var dispatcher = DispatcherQueue;
            viewModel.StatusMessage = "正在扫描文件夹…";

            var scan = await Task.Run(
                () => ScanFolders(
                    folders,
                    profile,
                    (scanned, found) => dispatcher.TryEnqueue(() =>
                    {
                        if (generation == importGeneration)
                        {
                            viewModel.StatusMessage =
                                $"正在扫描文件夹… 已扫描 {scanned} 个文件，找到 {found} 个文件";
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
                added += viewModel.AddFiles(candidates.GetRange(offset, count));
                viewModel.StatusMessage = $"正在导入… 已添加 {added} 个文件";
                await Task.Yield();
            }

            viewModel.StatusMessage = BuildFolderSummary(profile, added, candidates.Count, skippedDirectFiles, scan);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            viewModel.StatusMessage = "已停止导入文件夹。";
        }
        finally
        {
            isImporting = false;
            SetActionsEnabled(true);
            importGeneration++;
            importCancellation = null;
            cancellation.Dispose();
        }
    }

    private static FolderScanResult ScanFolders(
        IReadOnlyList<string> roots,
        PageProfile profile,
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
                foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    FileAttributes attributes;
                    try
                    {
                        attributes = entry.Attributes;
                    }
                    catch (Exception exception) when (IsAccessFailure(exception))
                    {
                        continue;
                    }

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        if ((attributes & FileAttributes.ReparsePoint) == 0)
                        {
                            pending.Push(entry.FullName);
                        }

                        continue;
                    }

                    scannedFiles++;
                    if (scannedFiles % ScanProgressInterval == 0)
                    {
                        onProgress(scannedFiles, files.Count);
                    }

                    if (!profile.Accepts(entry.FullName, fromFolder: true))
                    {
                        skippedFiles++;
                        continue;
                    }

                    if (!seen.Add(entry.FullName))
                    {
                        continue;
                    }

                    if (files.Count >= FolderFileLimit)
                    {
                        limitReached = true;
                        break;
                    }

                    files.Add(entry.FullName);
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
        PageProfile profile,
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
                var duplicateText = $"所选文件夹中的 {candidateCount} 个文件已在列表中，未重复添加";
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
            return $"文件夹中没有可导入的文件{detail}。{profile.Hint}";
        }

        var message = new StringBuilder($"已添加 {added} 个文件");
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

    private static PageProfile ResolveProfile(MediaPageViewModelBase viewModel) =>
        new(viewModel is VideoPageViewModel or OtherPageViewModel { SelectedOperation.Operation: OtherOperation.Snapshot }
            ? null
            : viewModel.AcceptedExtensions);

    private static bool IsAccessFailure(Exception exception) =>
        exception is UnauthorizedAccessException or IOException or SecurityException;

    // Capture the current operation before scanning on a worker thread.
    private sealed record PageProfile(IReadOnlySet<string>? Extensions)
    {
        public IEnumerable<string> PickerFilters => Extensions is null
            ? ["*"]
            : Extensions.Order(StringComparer.OrdinalIgnoreCase).Select(extension => "." + extension);

        public string Hint => Extensions is null
            ? "可直接选择文件，由 FFprobe 识别视频流。"
            : $"可选择 {string.Join("、", PickerFilters.Take(6))} 等文件。";

        public bool Accepts(string path, bool fromFolder)
        {
            if (Extensions is null)
            {
                return VideoInputPolicy.ShouldProbe(path, fromFolder);
            }

            var extension = Path.GetExtension(path);
            return extension.Length > 1 && Extensions.Contains(extension[1..]);
        }
    }

    private sealed record FolderScanResult(
        IReadOnlyList<string> Files,
        int ScannedFiles,
        int SkippedFiles,
        int SkippedDirectories,
        bool LimitReached);
}
