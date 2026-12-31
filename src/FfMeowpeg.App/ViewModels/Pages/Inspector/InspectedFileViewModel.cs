using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FfMeowpeg.App.Controls.Inspector;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Inspector;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace FfMeowpeg.App.ViewModels.Pages.Inspector;

public enum InspectorFileState
{
    Pending,
    Inspecting,
    Completed,
    Failed,
}

/// <summary>
/// One file row. Collapsed rows expose only the summary; <see cref="Detail"/> is created the first
/// time the row is expanded so heavy sections (stream lists, raw JSON, tree) stay cheap otherwise.
/// </summary>
public sealed partial class InspectedFileViewModel : ObservableObject
{
    private FileInspection? inspection;
    private string? timing;
    private readonly DispatcherQueue dispatcher;
    private readonly AudioCoverReader coverReader;

    public InspectedFileViewModel(string path, DispatcherQueue dispatcher, AudioCoverReader coverReader)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        this.coverReader = coverReader ?? throw new ArgumentNullException(nameof(coverReader));
        FullPath = path;
        FileName = Path.GetFileName(path);
    }

    public string FullPath { get; }

    public string FileName { get; }

    [ObservableProperty]
    private string containerText = "—";

    [ObservableProperty]
    private string durationText = "—";

    [ObservableProperty]
    private string resolutionText = "—";

    [ObservableProperty]
    private string codecText = "—";

    [ObservableProperty]
    private string bitRateText = "—";

    [ObservableProperty]
    private string sizeText = "—";

    [ObservableProperty]
    private string statusText = "排队中";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusToolTip))]
    private string errorMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoadingVisibility))]
    private InspectorFileState state = InspectorFileState.Pending;

    public Visibility LoadingVisibility => State is InspectorFileState.Pending or InspectorFileState.Inspecting
        ? Visibility.Visible : Visibility.Collapsed;

    [ObservableProperty]
    private bool isExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContentVisibility))]
    private InspectionDetailViewModel? detail;

    public Visibility ContentVisibility => Detail is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Full <c>probe-</c> log written for a failure, when one exists.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLog))]
    [NotifyPropertyChangedFor(nameof(LogVisibility))]
    [NotifyCanExecuteChangedFor(nameof(OpenLogCommand))]
    private string? logPath;

    public bool HasLog => !string.IsNullOrWhiteSpace(LogPath);

    /// <summary>Hides the failure-row "open log" action when no log could be written.</summary>
    public Visibility LogVisibility => HasLog ? Visibility.Visible : Visibility.Collapsed;

    [RelayCommand(CanExecute = nameof(HasLog))]
    private void OpenLog() => InspectorLogs.OpenFile(LogPath);

    /// <summary>Raised when a shell action cannot start, so the page can show one InfoBar for the reason.</summary>
    public event EventHandler<InspectorLaunchFailureEventArgs>? LaunchFailed;

    // Shell checks can block on a network share. Perform them only on explicit activation,
    // never in CanExecute while the list is binding or scrolling.
    [RelayCommand]
    private async Task OpenWithDefaultAppAsync() =>
        ReportLaunchResult(await Task.Run(() => InspectorShellLauncher.OpenWithDefaultApp(FullPath)));

    [RelayCommand]
    private async Task OpenContainingFolderAsync() =>
        ReportLaunchResult(await Task.Run(() => InspectorShellLauncher.OpenContainingFolder(FullPath)));

    private void ReportLaunchResult(string? reason)
    {
        if (reason is not null)
        {
            LaunchFailed?.Invoke(this, new InspectorLaunchFailureEventArgs(reason));
        }
    }

    public Visibility ErrorVisibility =>
        State == InspectorFileState.Failed ? Visibility.Visible : Visibility.Collapsed;

    public Visibility DetailVisibility =>
        IsExpanded ? Visibility.Visible : Visibility.Collapsed;

    public string ChevronGlyph => IsExpanded ? "\uE70E" : "\uE70D";

    public string? StatusToolTip => State switch
    {
        InspectorFileState.Completed => timing,
        InspectorFileState.Failed when !string.IsNullOrWhiteSpace(ErrorMessage) => ErrorMessage,
        _ => null,
    };

    public void BeginInspection()
    {
        State = InspectorFileState.Inspecting;
        StatusText = "解析中…";
    }

    public void Apply(FileInspection result, TimeSpan queueTime, TimeSpan probeTime)
    {
        ArgumentNullException.ThrowIfNull(result);

        inspection = result;
        ContainerText = InspectorFormatting.DescribeContainer(result.Format);
        DurationText = result.IsStillImageFile
            ? InspectorFormatting.FormatDuration(null)
            : InspectorFormatting.FormatDuration(InspectorFormatting.ResolveDuration(result));
        ResolutionText = DescribeResolution(result.Streams);
        CodecText = DescribeCodecs(result.Streams);
        BitRateText = InspectorFormatting.FormatBitRate(InspectionDisplay.BitRateForDisplay(result));
        SizeText = InspectorFormatting.FormatSize(result.Format.SizeBytes);

        timing = result.ProbeDuration is { } external && external <= probeTime
            ? $"排队 {FormatElapsed(queueTime)} · FFprobe {FormatElapsed(external)} · 其他处理 {FormatElapsed(probeTime - external)}"
            : $"排队 {FormatElapsed(queueTime)} · 探测 {FormatElapsed(probeTime)}";
        State = InspectorFileState.Completed;
        StatusText = result.Diagnostics.Count == 0 ? "已解析" : "已解析（有诊断）";
        ErrorMessage = string.Empty;
        LogPath = null;

        if (IsExpanded)
        {
            EnsureDetail();
        }
    }

    public void Fail(string message, string? logPath = null)
    {
        inspection = null;
        Detail = null;
        ErrorMessage = string.IsNullOrWhiteSpace(message) ? "解析失败，没有可用的诊断信息。" : message;
        LogPath = logPath;
        State = InspectorFileState.Failed;
        StatusText = "失败";
    }

    /// <summary>
    /// Marks a parsed document with no streams and ffprobe diagnostics as a failure while keeping the
    /// inspection, so the raw JSON and the diagnostics overview stay available when the row is expanded.
    /// </summary>
    public void FailInspection(FileInspection result, string message)
    {
        ArgumentNullException.ThrowIfNull(result);

        inspection = result;
        Detail = null;
        ContainerText = InspectorFormatting.DescribeContainer(result.Format);
        DurationText = InspectorFormatting.FormatDuration(null);
        ResolutionText = "—";
        CodecText = "—";
        BitRateText = InspectorFormatting.FormatBitRate(null);
        SizeText = InspectorFormatting.FormatSize(result.Format.SizeBytes);
        ErrorMessage = string.IsNullOrWhiteSpace(message) ? "解析失败，没有可用的诊断信息。" : message;
        LogPath = null;
        State = InspectorFileState.Failed;
        StatusText = "失败";

        if (IsExpanded)
        {
            EnsureDetail();
        }
    }

    partial void OnIsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(DetailVisibility));
        OnPropertyChanged(nameof(ChevronGlyph));
        if (value)
        {
            EnsureDetail();
        }
        else
        {
            Detail?.CancelCoverLoad();
        }
    }

    partial void OnStateChanged(InspectorFileState value)
    {
        OnPropertyChanged(nameof(ErrorVisibility));
        OnPropertyChanged(nameof(StatusToolTip));
    }

    private void EnsureDetail()
    {
        if (inspection is not null)
        {
            Detail ??= new InspectionDetailViewModel(inspection, dispatcher);
            _ = Detail.LoadCoverAsync(inspection, coverReader);
        }
    }

    private static string DescribeResolution(IReadOnlyList<InspectionStream> streams)
    {
        var video = streams.FirstOrDefault(stream =>
            (stream.Kind is MediaStreamKind.Video or MediaStreamKind.Image)
            && stream.Width is > 0
            && stream.Height is > 0);
        return video is null
            ? "—"
            : InspectorFormatting.FormatResolution(video.Width, video.Height);
    }

    private static string DescribeCodecs(IReadOnlyList<InspectionStream> streams)
    {
        var parts = new List<string>();
        if (streams.FirstOrDefault(stream => stream.Kind is MediaStreamKind.Video or MediaStreamKind.Image)
            is { } video)
        {
            parts.Add(video.CodecName);
        }

        if (streams.FirstOrDefault(stream => stream.Kind == MediaStreamKind.Audio) is { } audio)
        {
            parts.Add(audio.CodecName);
        }

        if (parts.Count == 0 && streams.Count > 0)
        {
            parts.Add(streams[0].CodecName);
        }

        return parts.Count == 0 ? "—" : string.Join(" · ", parts);
    }

    private static string FormatElapsed(TimeSpan elapsed) => elapsed.TotalSeconds < 1
        ? $"{elapsed.TotalMilliseconds:0} 毫秒"
        : $"{elapsed.TotalSeconds:0.00} 秒";
}

/// <summary>Carries the user-facing reason a row's open/reveal action could not start.</summary>
public sealed class InspectorLaunchFailureEventArgs : EventArgs
{
    public InspectorLaunchFailureEventArgs(string message)
    {
        Message = message;
    }

    public string Message { get; }
}
