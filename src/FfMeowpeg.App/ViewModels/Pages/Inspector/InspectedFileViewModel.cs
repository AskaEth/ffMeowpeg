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
    private readonly DispatcherQueue dispatcher;

    public InspectedFileViewModel(string path, DispatcherQueue dispatcher)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        FullPath = path;
        FileName = Path.GetFileName(path);
        sizeText = InspectorFormatting.FormatSize(TryGetFileSize(path));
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
    private InspectorFileState state = InspectorFileState.Pending;

    [ObservableProperty]
    private bool isExpanded;

    [ObservableProperty]
    private InspectionDetailViewModel? detail;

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

    public bool CanOpenFile => InspectorShellLauncher.FileExists(FullPath);

    [RelayCommand(CanExecute = nameof(CanOpenFile))]
    private void OpenWithDefaultApp() =>
        ReportLaunchResult(InspectorShellLauncher.OpenWithDefaultApp(FullPath));

    [RelayCommand(CanExecute = nameof(CanOpenFile))]
    private void OpenContainingFolder() =>
        ReportLaunchResult(InspectorShellLauncher.OpenContainingFolder(FullPath));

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

    public string? StatusToolTip =>
        State == InspectorFileState.Failed && !string.IsNullOrWhiteSpace(ErrorMessage)
            ? ErrorMessage
            : null;

    public void BeginInspection()
    {
        State = InspectorFileState.Inspecting;
        StatusText = "解析中…";
    }

    public void Apply(FileInspection result)
    {
        ArgumentNullException.ThrowIfNull(result);

        inspection = result;
        ContainerText = DescribeContainer(result.Format);
        DurationText = result.IsStillImageFile
            ? InspectorFormatting.FormatDuration(null)
            : InspectorFormatting.FormatDuration(ResolveDuration(result));
        ResolutionText = DescribeResolution(result.Streams);
        CodecText = DescribeCodecs(result.Streams);
        BitRateText = InspectorFormatting.FormatBitRate(InspectionDisplay.BitRateForDisplay(result));
        SizeText = InspectorFormatting.FormatSize(result.Format.SizeBytes ?? TryGetFileSize(FullPath));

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
        ContainerText = DescribeContainer(result.Format);
        DurationText = InspectorFormatting.FormatDuration(null);
        ResolutionText = "—";
        CodecText = "—";
        BitRateText = InspectorFormatting.FormatBitRate(null);
        SizeText = InspectorFormatting.FormatSize(result.Format.SizeBytes ?? TryGetFileSize(FullPath));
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
    }

    partial void OnStateChanged(InspectorFileState value)
    {
        OnPropertyChanged(nameof(ErrorVisibility));
        OnPropertyChanged(nameof(StatusToolTip));
    }

    private void EnsureDetail()
    {
        if (Detail is null && inspection is not null)
        {
            Detail = new InspectionDetailViewModel(inspection, dispatcher);
        }
    }

    private static string DescribeContainer(InspectionFormat format)
    {
        if (format.FormatLongName is { Length: > 0 } longName)
        {
            return string.IsNullOrWhiteSpace(format.FormatName)
                ? longName
                : $"{longName}（{format.FormatName}）";
        }

        return string.IsNullOrWhiteSpace(format.FormatName) ? "—" : format.FormatName;
    }

    private static TimeSpan? ResolveDuration(FileInspection inspection)
    {
        if (inspection.Format.Duration is { } duration)
        {
            return duration;
        }

        TimeSpan? longest = null;
        foreach (var stream in inspection.Streams)
        {
            if (stream.Duration is { } streamDuration
                && (longest is null || streamDuration > longest.Value))
            {
                longest = streamDuration;
            }
        }

        return longest;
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

    private static long? TryGetFileSize(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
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
