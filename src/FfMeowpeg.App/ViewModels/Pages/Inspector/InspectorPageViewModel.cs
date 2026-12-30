using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FfMeowpeg.App.Controls.Inspector;
using FfMeowpeg.Core.Inspector;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FfMeowpeg.App.ViewModels.Pages.Inspector;

/// <summary>
/// Inspector page state: the imported row list, the three-slot inspection queue and the accordion
/// coordination. Inspection rows are independent: one failure never stops the others.
/// </summary>
public sealed partial class InspectorPageViewModel : ObservableObject
{
    private const int MaxConcurrentInspections = 3;

    private readonly IFfprobeInspectionService inspectionService;
    private readonly DispatcherQueue dispatcher;
    private readonly SemaphoreSlim inspectionSlots = new(MaxConcurrentInspections, MaxConcurrentInspections);
    private readonly HashSet<string> knownPaths = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource inspectionCancellation = new();
    private int completedCount;
    private int failedCount;

    public InspectorPageViewModel(IFfprobeInspectionService inspectionService, DispatcherQueue dispatcher)
    {
        this.inspectionService = inspectionService ?? throw new ArgumentNullException(nameof(inspectionService));
        this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        Files.CollectionChanged += OnFilesChanged;
    }

    public string Title => "文件解析";

    public string Subtitle => "批量导入文件或文件夹，查看容器、流、章节与原始 JSON；解析在后台进行，不转码。";

    public string IconGlyph => "\uE8A5";

    public ObservableCollection<InspectedFileViewModel> Files { get; } = [];

    public bool HasFiles => Files.Count > 0;

    public bool CanClear => HasFiles && !IsImporting;

    public string FileCountText => $"{Files.Count} 个文件";

    public string ProgressText
    {
        get
        {
            if (Files.Count == 0)
            {
                return "尚未导入文件";
            }

            var finished = completedCount + failedCount;
            return failedCount == 0
                ? $"已解析 {finished} / {Files.Count}"
                : $"已解析 {finished} / {Files.Count}，失败 {failedCount}";
        }
    }

    public string DropZoneTitle => HasFiles ? "继续添加文件" : "拖入媒体文件或文件夹";

    public string DropZoneHint => HasFiles
        ? "拖放更多文件或文件夹，或从本地选择。"
        : "支持 ffprobe 能识别的任意格式；文件夹会递归扫描。";

    public Visibility EmptyStateVisibility => HasFiles ? Visibility.Collapsed : Visibility.Visible;

    public Visibility DropOverlayVisibility => IsDropActive ? Visibility.Visible : Visibility.Collapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DropOverlayVisibility))]
    private bool isDropActive;

    [ObservableProperty]
    private bool isImporting;

    [ObservableProperty]
    private string statusMessage = "尚未导入文件";

    [ObservableProperty]
    private bool isErrorOpen;

    [ObservableProperty]
    private string errorTitle = string.Empty;

    [ObservableProperty]
    private string errorMessage = string.Empty;

    [ObservableProperty]
    private InfoBarSeverity errorSeverity = InfoBarSeverity.Error;

    public bool CanImport => !IsImporting;

    public int AddFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var added = 0;
        var newRows = new List<InspectedFileViewModel>();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !knownPaths.Add(path))
            {
                continue;
            }

            var row = new InspectedFileViewModel(path, dispatcher);
            row.PropertyChanged += OnFilePropertyChanged;
            row.LaunchFailed += OnRowLaunchFailed;
            Files.Add(row);
            newRows.Add(row);
            added++;
        }

        foreach (var row in newRows)
        {
            _ = InspectRowAsync(row, inspectionCancellation.Token);
        }

        if (added > 0)
        {
            StatusMessage = $"已添加 {added} 个文件，正在解析…";
        }

        return added;
    }

    public void SetDropActive(bool active) => IsDropActive = active;

    public void SetStatus(string message) => StatusMessage = message;

    /// <summary>Called after a folder scan ends so a completion message can replace the scan summary.</summary>
    public void NotifyImportFinished() => UpdateProgress();

    public void ReportError(string title, string message)
    {
        ErrorTitle = title;
        ErrorMessage = message;
        ErrorSeverity = InfoBarSeverity.Error;
        IsErrorOpen = true;
        StatusMessage = message;
    }

    /// <summary>Opens <c>%LOCALAPPDATA%\YeiJ\ffMeowpeg\logs\jobs</c>; failures are swallowed.</summary>
    [RelayCommand]
    private void OpenLogDirectory() => InspectorLogs.OpenDirectory();

    [RelayCommand(CanExecute = nameof(CanClear))]
    private void Clear()
    {
        inspectionCancellation.Cancel();
        inspectionCancellation.Dispose();
        inspectionCancellation = new CancellationTokenSource();

        foreach (var row in Files)
        {
            row.PropertyChanged -= OnFilePropertyChanged;
            row.LaunchFailed -= OnRowLaunchFailed;
        }

        Files.Clear();
        knownPaths.Clear();
        completedCount = 0;
        failedCount = 0;
        IsErrorOpen = false;
        StatusMessage = "就绪";
        OnPropertyChanged(nameof(ProgressText));
    }

    partial void OnIsImportingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanImport));
        OnPropertyChanged(nameof(CanClear));
        ClearCommand.NotifyCanExecuteChanged();
    }

    private async Task InspectRowAsync(InspectedFileViewModel row, CancellationToken cancellationToken)
    {
        row.BeginInspection();

        try
        {
            await inspectionSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var result = await inspectionService
                    .InspectAsync(row.FullPath, cancellationToken)
                    .ConfigureAwait(false);
                dispatcher.TryEnqueue(() => ApplyResult(row, result));
            }
            finally
            {
                inspectionSlots.Release();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            dispatcher.TryEnqueue(() => ApplyFailure(row, exception));
        }
    }

    private void ApplyResult(InspectedFileViewModel row, FileInspection result)
    {
        if (!Files.Contains(row))
        {
            return;
        }

        if (InspectionDisplay.HasNothingToInspect(result))
        {
            // ffprobe read an error document but no streams (e.g. a truncated MP4 without its moov atom):
            // show it as failed so the diagnostics reach the row status/tooltip instead of an all-dash row.
            row.FailInspection(result, InspectionDisplay.DescribeDiagnostics(result));
            failedCount++;
        }
        else
        {
            row.Apply(result);
            completedCount++;
        }

        UpdateProgress();
    }

    private void ApplyFailure(InspectedFileViewModel row, Exception exception)
    {
        if (!Files.Contains(row))
        {
            return;
        }

        row.Fail(
            DescribeFailure(exception),
            exception is FileInspectionException inspection ? inspection.LogPath : null);
        failedCount++;
        UpdateProgress();
    }

    private void UpdateProgress()
    {
        OnPropertyChanged(nameof(ProgressText));

        if (!IsImporting
            && Files.Count > 0
            && completedCount + failedCount >= Files.Count)
        {
            StatusMessage = failedCount == 0
                ? $"解析完成：{completedCount} 个文件。"
                : $"解析完成：{completedCount} 个成功，{failedCount} 个失败。";
        }
    }

    /// <summary>
    /// The failure message already contains the translated title, the suggestion, the cause and the log
    /// path; appending the raw stderr line again would duplicate it, so the message is used as-is.
    /// </summary>
    private static string DescribeFailure(Exception exception) => exception.Message;

    private void OnFilePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InspectedFileViewModel.IsExpanded)
            && sender is InspectedFileViewModel expanded
            && expanded.IsExpanded)
        {
            foreach (var row in Files)
            {
                if (!ReferenceEquals(row, expanded) && row.IsExpanded)
                {
                    row.IsExpanded = false;
                }
            }
        }
    }

    private void OnRowLaunchFailed(object? sender, InspectorLaunchFailureEventArgs e) =>
        ReportError("无法打开", e.Message);

    private void OnFilesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            knownPaths.Clear();
        }

        OnPropertyChanged(nameof(HasFiles));
        OnPropertyChanged(nameof(CanClear));
        OnPropertyChanged(nameof(FileCountText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(EmptyStateVisibility));
        OnPropertyChanged(nameof(DropZoneTitle));
        OnPropertyChanged(nameof(DropZoneHint));
        ClearCommand.NotifyCanExecuteChanged();
    }
}
