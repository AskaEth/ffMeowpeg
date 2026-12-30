using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FfMeowpeg.App.Services;
using FfMeowpeg.App.ViewModels.Pages;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Other;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FfMeowpeg.App.ViewModels.Pages.Other;

public enum OtherOperation
{
    Subtitle,
    Remux,
    ImageSequence,
    Repair,
    Metadata
}

public sealed record OtherOperationOption(
    OtherOperation Operation,
    string Label,
    string Description,
    string FileFilterText,
    IReadOnlyList<string> FileTypeFilters)
{
    public override string ToString() => Label;
}

public sealed record SubtitleFormatOption(SubtitleFormat Format, string Label)
{
    public override string ToString() => Label;
}

public sealed record RemuxContainerOption(RemuxContainer Container)
{
    public string Label => Container.DisplayName;

    public override string ToString() => Label;
}

public sealed record SequenceCodecOption(string Codec, string Label, string Extension)
{
    public override string ToString() => Label;
}

public sealed record RepairModeOption(RepairMode Mode, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One row of the output preview: where a source file will land.</summary>
public sealed record OutputPreviewItem(string SourcePath, string RelativePath, string OutputPath)
{
    public string RelativeDisplay => string.IsNullOrEmpty(RelativePath) ? "（扁平）" : RelativePath;
}

/// <summary>
/// Other page state: the operation selector, its parameter panels, the argv preview and the
/// enqueue/progress loop. Output paths are resolved here (including directory mirroring); conflict
/// renaming and the temporary file stay with the core output planner.
/// </summary>
public sealed partial class OtherPageViewModel : MediaPageViewModelBase
{
    private static readonly IReadOnlyList<OtherOperationOption> Operations =
    [
        new(
            OtherOperation.Subtitle,
            "字幕转换",
            "SRT / ASS / WebVTT 互转，时间轴平移与缩放，合并多条字幕或截取时间段。",
            "支持 .srt .ass .ssa .vtt .webvtt",
            [".srt", ".ass", ".ssa", ".vtt", ".webvtt"]),
        new(
            OtherOperation.Remux,
            "混流 / 解封装",
            "任意容器互转与轨道选择；全部流复制，元数据、章节与 faststart 可选。",
            "支持 .mkv .mp4 .mov .m4v .ts .webm .avi .flv",
            [".mkv", ".mp4", ".mov", ".m4v", ".ts", ".m2ts", ".webm", ".avi", ".flv"]),
        new(
            OtherOperation.ImageSequence,
            "图像序列",
            "image2 序列合成视频；选择一个带编号的帧即可自动生成模式。",
            "支持 .png .jpg .jpeg .bmp .tif .tiff .webp",
            [".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".webp"]),
        new(
            OtherOperation.Repair,
            "损坏修复",
            "容错解码、丢弃损坏包并重建时间戳；可流复制或重编码。",
            "支持 .mkv .mp4 .mov .ts .avi .flv .webm .wmv .mpg",
            [".mkv", ".mp4", ".mov", ".m4v", ".ts", ".m2ts", ".avi", ".flv", ".webm", ".wmv", ".mpg", ".mpeg"]),
        new(
            OtherOperation.Metadata,
            "元数据编辑",
            "以流复制方式改写标题、作者等标签，可清空原有元数据。",
            "支持 .mkv .mp4 .mov .m4a .mp3 .flac .opus .ogg",
            [".mkv", ".mp4", ".mov", ".m4a", ".mp3", ".flac", ".opus", ".ogg", ".oga"]),
    ];

    private static readonly IReadOnlyList<SubtitleFormatOption> SubtitleFormats =
    [
        new(SubtitleFormat.SubRip, "SubRip (SRT)"),
        new(SubtitleFormat.Ass, "ASS / SSA"),
        new(SubtitleFormat.WebVtt, "WebVTT"),
    ];

    private static readonly IReadOnlyList<RemuxContainerOption> RemuxContainers =
        RemuxContainerCatalog.All.Select(container => new RemuxContainerOption(container)).ToArray();

    private static readonly IReadOnlyList<SequenceCodecOption> SequenceCodecs =
    [
        new("libx264", "H.264 (libx264)", ".mp4"),
        new("libx265", "H.265 (libx265)", ".mp4"),
        new("libvpx-vp9", "VP9 (libvpx-vp9)", ".webm"),
    ];

    private static readonly IReadOnlyList<RepairModeOption> RepairModes =
    [
        new(RepairMode.Remux, "流复制（无损，重建容器时间戳）"),
        new(RepairMode.Reencode, "重编码（丢弃坏帧）"),
    ];

    private readonly IJobQueue jobQueue;
    private readonly IMediaProbe mediaProbe;
    private readonly IProgressAggregator progressAggregator;
    private readonly DispatcherQueue dispatcher;
    private readonly Dictionary<string, MediaInfo> mediaInfos = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, IReadOnlyList<MediaFileRowViewModel>> jobRows = [];
    private readonly HashSet<string> probedPaths = new(StringComparer.OrdinalIgnoreCase);

    private string? mirrorRoot;
    private string? outputDirectoryWarning;
    private bool updatingMirrorDefaults;
    private bool mirrorPreferenceSetByUser;
    private bool remuxContainerIsMp4Family;

    public OtherPageViewModel(
        IJobQueue jobQueue,
        IMediaProbe mediaProbe,
        IProgressAggregator progressAggregator,
        ISettingsService settingsService,
        DispatcherQueue dispatcher)
        : base(
            settingsService,
            "其他",
            "字幕转换、混流、图像序列、损坏修复与元数据编辑。",
            "\uE7C3",
            "尚未导入文件",
            "把字幕或媒体文件拖到窗口，或从本地选择文件。",
            "选择文件")
    {
        this.jobQueue = jobQueue ?? throw new ArgumentNullException(nameof(jobQueue));
        this.mediaProbe = mediaProbe ?? throw new ArgumentNullException(nameof(mediaProbe));
        this.progressAggregator = progressAggregator ?? throw new ArgumentNullException(nameof(progressAggregator));
        this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        Files.CollectionChanged += OnFilesChanged;
        progressAggregator.JobProgressChanged += OnJobProgressChanged;
        PropertyChanged += OnViewModelPropertyChanged;
        UpdateMirrorState();
        UpdateCommandPreview();
    }

    public IReadOnlyList<OtherOperationOption> OperationOptions => Operations;

    public IReadOnlyList<SubtitleFormatOption> SubtitleFormatOptions => SubtitleFormats;

    public IReadOnlyList<RemuxContainerOption> RemuxContainerOptions => RemuxContainers;

    public IReadOnlyList<SequenceCodecOption> SequenceCodecOptions => SequenceCodecs;

    public IReadOnlyList<RepairModeOption> RepairModeOptions => RepairModes;

    /// <summary>
    /// The shared Start button binds <c>StartCommand</c>; hiding the shell placeholder makes it enqueue
    /// the other-page jobs instead of showing the preview message.
    /// </summary>
    public new IRelayCommand StartCommand => EnqueueCommand;

    public bool CanEnqueue => HasFiles && !IsBusy;

    public IReadOnlyList<string> CurrentFileTypeFilters => SelectedOperation.FileTypeFilters;

    public string CurrentFileFilterText => SelectedOperation.FileFilterText;

    public bool CanUseFastStart => SelectedRemuxContainer.Container.SupportsFastStart;

    public bool CanUseExplicitTracks => RemuxTracks.Count > 0;

    public Visibility RemuxTypeSelectionVisibility =>
        UseExplicitTrackSelection ? Visibility.Collapsed : Visibility.Visible;

    public Visibility RemuxTrackListVisibility =>
        UseExplicitTrackSelection ? Visibility.Visible : Visibility.Collapsed;

    public Visibility SubtitlePanelVisibility => PanelVisibility(OtherOperation.Subtitle);

    public Visibility RemuxPanelVisibility => PanelVisibility(OtherOperation.Remux);

    public Visibility SequencePanelVisibility => PanelVisibility(OtherOperation.ImageSequence);

    public Visibility RepairPanelVisibility => PanelVisibility(OtherOperation.Repair);

    public Visibility MetadataPanelVisibility => PanelVisibility(OtherOperation.Metadata);

    public Visibility TrimOptionsVisibility =>
        EnableSubtitleTrim ? Visibility.Visible : Visibility.Collapsed;

    [ObservableProperty]
    private OtherOperationOption selectedOperation = Operations[0];

    [ObservableProperty]
    private SubtitleFormatOption selectedSubtitleFormat = SubtitleFormats[0];

    [ObservableProperty]
    private double subtitleOffsetSeconds;

    [ObservableProperty]
    private double subtitleScale = 1;

    [ObservableProperty]
    private bool enableSubtitleTrim;

    [ObservableProperty]
    private double subtitleTrimStartSeconds;

    [ObservableProperty]
    private double subtitleTrimEndSeconds;

    [ObservableProperty]
    private bool enableSubtitleMerge;

    [ObservableProperty]
    private RemuxContainerOption selectedRemuxContainer = RemuxContainers[0];

    [ObservableProperty]
    private bool keepVideo = true;

    [ObservableProperty]
    private bool keepAudio = true;

    [ObservableProperty]
    private bool keepSubtitles = true;

    [ObservableProperty]
    private bool preserveMetadata = true;

    [ObservableProperty]
    private bool preserveChapters = true;

    [ObservableProperty]
    private bool fastStart;

    [ObservableProperty]
    private bool useExplicitTrackSelection;

    [ObservableProperty]
    private IReadOnlyList<RemuxTrackOption> remuxTracks = [];

    [ObservableProperty]
    private string remuxTrackSummary = "探测首个文件后可逐轨选择。";

    [ObservableProperty]
    private double sequenceFrameRate = 25;

    [ObservableProperty]
    private double sequenceStartNumber;

    [ObservableProperty]
    private SequenceCodecOption selectedSequenceCodec = SequenceCodecs[0];

    [ObservableProperty]
    private double sequenceCrf = 20;

    [ObservableProperty]
    private string sequencePattern = string.Empty;

    [ObservableProperty]
    private RepairModeOption selectedRepairMode = RepairModes[0];

    [ObservableProperty]
    private double repairCrf = 23;

    [ObservableProperty]
    private bool rebuildTimestamps = true;

    [ObservableProperty]
    private bool discardCorrupt = true;

    [ObservableProperty]
    private string metadataTitle = string.Empty;

    [ObservableProperty]
    private string metadataArtist = string.Empty;

    [ObservableProperty]
    private string metadataAlbum = string.Empty;

    [ObservableProperty]
    private string metadataComment = string.Empty;

    [ObservableProperty]
    private string metadataExtra = string.Empty;

    [ObservableProperty]
    private bool clearExistingMetadata;

    [ObservableProperty]
    private bool preserveSubdirectories = true;

    [ObservableProperty]
    private bool canMirrorOutput;

    [ObservableProperty]
    private string mirrorHint = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<OutputPreviewItem> outputPreviews = [];

    [ObservableProperty]
    private string commandPreview = string.Empty;

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private bool isErrorOpen;

    [ObservableProperty]
    private string errorTitle = string.Empty;

    [ObservableProperty]
    private string errorMessage = string.Empty;

    [ObservableProperty]
    private InfoBarSeverity errorSeverity = InfoBarSeverity.Error;

    /// <summary>Adds files picked through the operation-specific filter of the parameter panel.</summary>
    public void AddFilesForOperation(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var incoming = paths.Where(path => !string.IsNullOrWhiteSpace(path)).ToList();
        if (incoming.Count == 0)
        {
            return;
        }

        var accepted = incoming.Where(IsSupported).ToList();
        var rejected = incoming.Count - accepted.Count;
        AddFiles(accepted);

        if (rejected > 0)
        {
            ShowError(
                InfoBarSeverity.Warning,
                "已按操作类型过滤",
                $"当前操作只接受 {SelectedOperation.FileFilterText}，已跳过 {rejected} 个文件。");
        }
    }

    public void ShowError(InfoBarSeverity severity, string title, string message)
    {
        ErrorSeverity = severity;
        ErrorTitle = title;
        ErrorMessage = message;
        IsErrorOpen = true;
    }

    [RelayCommand(CanExecute = nameof(CanEnqueue))]
    private void Enqueue()
    {
        if (Files.Count == 0)
        {
            return;
        }

        IsBusy = true;
        IsErrorOpen = false;
        var queued = 0;
        var failures = new List<string>();
        var skipped = new List<string>();

        try
        {
            var rows = Files.ToList();
            var supported = new List<MediaFileRowViewModel>();
            foreach (var row in rows)
            {
                if (IsSupported(row.FullPath))
                {
                    supported.Add(row);
                }
                else
                {
                    skipped.Add(row.FileName);
                }
            }

            if (supported.Count == 0)
            {
                ShowError(
                    InfoBarSeverity.Error,
                    "没有可处理的文件",
                    $"当前操作只接受 {SelectedOperation.FileFilterText}。");
                StatusMessage = "没有任务入队。";
                return;
            }

            if (ResolveOutputDirectory(rows.FirstOrDefault()?.FullPath).Warning is { } outputWarning)
            {
                ShowError(InfoBarSeverity.Warning, "输出目录已回退", outputWarning);
            }

            var jobs = BuildJobs(supported);
            foreach (var job in jobs)
            {
                try
                {
                    var jobId = jobQueue.Enqueue(new JobDefinition(
                        job.Kind,
                        job.Rows[0].FullPath,
                        job.Plan.OutputPath,
                        job.Plan.Arguments));
                    jobRows[jobId] = job.Rows;
                    foreach (var row in job.Rows)
                    {
                        row.StatusText = "已入队";
                        row.Percent = 0;
                    }

                    if (progressAggregator.GetJobProgress(jobId) is { } snapshot)
                    {
                        ApplyJobProgress(snapshot);
                    }

                    queued++;
                }
                catch (FileNotFoundException exception)
                {
                    ShowError(InfoBarSeverity.Error, "无法开始", exception.Message);
                    break;
                }
                catch (Exception exception)
                {
                    failures.Add($"{job.Rows[0].FileName}：{exception.Message}");
                }
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            ShowError(InfoBarSeverity.Error, "参数无效", exception.Message);
        }
        finally
        {
            IsBusy = false;
        }

        if (skipped.Count > 0)
        {
            ShowError(
                InfoBarSeverity.Warning,
                "部分文件已跳过",
                $"当前操作只接受 {SelectedOperation.FileFilterText}，跳过 {skipped.Count} 个文件。");
        }

        if (failures.Count > 0)
        {
            ShowError(InfoBarSeverity.Error, "部分文件未入队", string.Join("\n", failures));
        }

        StatusMessage = queued > 0 ? $"已入队 {queued} 个任务。" : "没有任务入队。";
    }

    private sealed record PlannedJob(OtherJobPlan Plan, IReadOnlyList<MediaFileRowViewModel> Rows, MediaKind Kind);

    private IReadOnlyList<PlannedJob> BuildJobs(IReadOnlyList<MediaFileRowViewModel> rows)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        switch (SelectedOperation.Operation)
        {
            case OtherOperation.Subtitle:
                if (EnableSubtitleMerge)
                {
                    return [BuildSubtitleMergeJob(rows)];
                }

                return rows.Select(BuildSubtitleJob).ToList();
            case OtherOperation.Remux:
                return rows.Select(BuildRemuxJob).ToList();
            case OtherOperation.ImageSequence:
                return [BuildSequenceJob(rows[0])];
            case OtherOperation.Repair:
                return rows.Select(BuildRepairJob).ToList();
            case OtherOperation.Metadata:
                return rows.Select(BuildMetadataJob).ToList();
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(rows),
                    SelectedOperation.Operation,
                    "Unknown operation.");
        }
    }

    private PlannedJob BuildSubtitleJob(MediaFileRowViewModel row)
    {
        var format = SelectedSubtitleFormat.Format;
        var extension = SubtitleFormatCatalog.GetExtension(format);
        var timing = CreateTiming();
        var outputPath = BuildOutputPath(row.FullPath, EnableSubtitleTrim ? "_cut" : "_sub", extension);
        OtherJobPlan plan;
        if (EnableSubtitleTrim)
        {
            var start = ClampSeconds(FiniteOr(SubtitleTrimStartSeconds, 0));
            var endValue = ClampSeconds(FiniteOr(SubtitleTrimEndSeconds, 0));
            var end = endValue > start
                ? TimeSpan.FromSeconds(endValue)
                : (TimeSpan?)null;
            plan = new SubtitleJobBuilder().BuildTrim(
                row.FullPath,
                outputPath,
                format,
                new SubtitleTrim(TimeSpan.FromSeconds(start), end),
                timing);
        }
        else
        {
            plan = new SubtitleJobBuilder().BuildConvert(row.FullPath, outputPath, format, timing);
        }

        return new PlannedJob(plan, [row], MediaKind.Subtitle);
    }

    private PlannedJob BuildSubtitleMergeJob(IReadOnlyList<MediaFileRowViewModel> rows)
    {
        var format = SelectedSubtitleFormat.Format;
        if (!SubtitleFormatCatalog.CanMergeIntoContainer(format))
        {
            throw new ArgumentException("合并输出为 MKV 容器，只能使用 SRT 或 ASS 编码。");
        }

        var tracks = rows
            .Select(row => new SubtitleMergeTrack(row.FullPath))
            .ToList();
        var outputPath = BuildOutputPath(rows[0].FullPath, "_merged", ".mkv");
        var plan = new SubtitleJobBuilder().BuildMerge(tracks, outputPath, format);
        return new PlannedJob(plan, rows, MediaKind.Subtitle);
    }

    private PlannedJob BuildRemuxJob(MediaFileRowViewModel row)
    {
        var isMp4Family = RemuxContainerCatalog.IsMp4Family(SelectedRemuxContainer.Container.Extension);

        IReadOnlyList<int>? indexes = null;
        if (UseExplicitTrackSelection)
        {
            indexes = RemuxTracks
                .Where(track => track.IsSelected)
                .Select(track => track.StreamIndex)
                .ToArray();
            if (indexes.Count == 0)
            {
                throw new ArgumentException("逐轨选择时至少要勾选一条轨道。");
            }

            if (isMp4Family && RemuxTracks.Any(track => track.IsSelected && track.IsSubtitle))
            {
                throw new ArgumentException("MP4/MOV 不能以流复制方式携带文本字幕，请取消字幕轨或改选 MKV。");
            }

            if (mediaInfos.TryGetValue(row.FullPath, out var info) && info.Streams is { } streams)
            {
                var missing = indexes
                    .Where(index => streams.All(stream => stream.Index != index))
                    .ToArray();
                if (missing.Length > 0)
                {
                    throw new ArgumentException(
                        $"{row.FileName} 不包含轨道 {string.Join(", ", missing)}，请在混流面板中重新选择。");
                }
            }
        }
        else if (isMp4Family && KeepSubtitles)
        {
            throw new ArgumentException("MP4/MOV 不能以流复制方式携带文本字幕，请取消“字幕”或改选 MKV。");
        }

        var settings = new RemuxSettings
        {
            KeepVideo = KeepVideo,
            KeepAudio = KeepAudio,
            KeepSubtitles = KeepSubtitles,
            StreamIndexes = indexes,
            PreserveMetadata = PreserveMetadata,
            PreserveChapters = PreserveChapters,
            FastStart = FastStart,
        };
        var outputPath = BuildOutputPath(row.FullPath, "_remux", SelectedRemuxContainer.Container.Extension);
        var plan = new RemuxJobBuilder().Build(row.FullPath, outputPath, settings);
        return new PlannedJob(plan, [row], MediaKind.Other);
    }

    private PlannedJob BuildSequenceJob(MediaFileRowViewModel row)
    {
        var pattern = ResolveSequencePattern();
        if (pattern is null)
        {
            throw new ArgumentException(
                "序列需要文件名以数字结尾的首帧（例如 shot_0042.png），或在面板中填写 %04d 模式。");
        }

        var settings = new ImageSequenceSettings
        {
            FrameRate = FiniteOr(SequenceFrameRate, 25),
            StartNumber = Math.Max(0, (int)Math.Round(FiniteOr(SequenceStartNumber, 0))),
            VideoCodec = SelectedSequenceCodec.Codec,
            Crf = RoundedCrf(SequenceCrf, 20),
        };
        var plan = new ImageSequenceJobBuilder().Build(pattern, BuildSequenceOutputPath(pattern), settings);
        return new PlannedJob(plan, [row], MediaKind.Other);
    }

    private PlannedJob BuildRepairJob(MediaFileRowViewModel row)
    {
        var settings = new RepairSettings
        {
            Mode = SelectedRepairMode.Mode,
            RebuildTimestamps = RebuildTimestamps,
            DiscardCorrupt = DiscardCorrupt,
            Crf = RoundedCrf(RepairCrf, 23),
        };
        var outputPath = BuildOutputPath(row.FullPath, "_fixed", OutputExtensionFor(row.FullPath));
        var plan = new RepairJobBuilder().Build(row.FullPath, outputPath, settings);
        return new PlannedJob(plan, [row], MediaKind.Other);
    }

    private PlannedJob BuildMetadataJob(MediaFileRowViewModel row)
    {
        var entries = new List<MediaMetadataEntry>();
        AddMetadataEntry(entries, "title", MetadataTitle);
        AddMetadataEntry(entries, "artist", MetadataArtist);
        AddMetadataEntry(entries, "album", MetadataAlbum);
        AddMetadataEntry(entries, "comment", MetadataComment);
        foreach (var line in SplitLines(MetadataExtra))
        {
            var separator = line.IndexOf('=');
            if (separator <= 0)
            {
                throw new ArgumentException($"额外元数据行“{line}”需要 key=value 格式。");
            }

            entries.Add(new MediaMetadataEntry(line[..separator].Trim(), line[(separator + 1)..].Trim()));
        }

        var settings = new MetadataEditSettings
        {
            Entries = entries,
            ClearExisting = ClearExistingMetadata,
        };
        var outputPath = BuildOutputPath(row.FullPath, "_tagged", OutputExtensionFor(row.FullPath));
        var plan = new MetadataJobBuilder().Build(row.FullPath, outputPath, settings);
        return new PlannedJob(plan, [row], MediaKind.Other);
    }

    private static void AddMetadataEntry(List<MediaMetadataEntry> entries, string key, string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            entries.Add(new MediaMetadataEntry(key, value.Trim()));
        }
    }

    private static IEnumerable<string> SplitLines(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        return text
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'));
    }

    private SubtitleTiming CreateTiming()
    {
        var offset = ClampSeconds(FiniteOr(SubtitleOffsetSeconds, 0));
        var scale = FiniteOr(SubtitleScale, 1);
        return new SubtitleTiming
        {
            Offset = TimeSpan.FromSeconds(offset),
            Scale = scale > 0 ? scale : 1,
        };
    }

    private static double FiniteOr(double value, double fallback) => double.IsFinite(value) ? value : fallback;

    private static double ClampSeconds(double value) =>
        Math.Clamp(value, -315_360_000, 315_360_000);

    private static int RoundedCrf(double value, int fallback) =>
        double.IsFinite(value) ? (int)Math.Round(Math.Clamp(value, 0, 63)) : fallback;

    private string? ResolveSequencePattern()
    {
        if (!string.IsNullOrWhiteSpace(SequencePattern))
        {
            return SequencePattern.Trim();
        }

        var first = Files.FirstOrDefault();
        return first is not null && ImageSequenceJobBuilder.TryCreatePattern(first.FullPath, out var derived)
            ? derived
            : null;
    }

    private bool IsSupported(string path)
    {
        var extension = Path.GetExtension(path);
        return SelectedOperation.FileTypeFilters.Any(filter =>
            string.Equals(filter, extension, StringComparison.OrdinalIgnoreCase));
    }

    private string BuildOutputPath(string sourcePath, string suffix, string extension)
    {
        var baseDirectory = ResolveBaseOutputDirectory(sourcePath);
        var relative = PreserveSubdirectories && CanMirrorOutput && mirrorRoot is not null
            ? OutputMirrorPlanner.GetRelativeSubdirectory(sourcePath, mirrorRoot)
            : string.Empty;
        var fileName = Path.GetFileNameWithoutExtension(sourcePath) + suffix + extension;
        return OutputMirrorPlanner.BuildOutputPath(baseDirectory, relative, fileName);
    }

    private string BuildSequenceOutputPath(string pattern)
    {
        var baseDirectory = ResolveBaseOutputDirectory(pattern);
        var relative = PreserveSubdirectories && CanMirrorOutput && mirrorRoot is not null
            ? OutputMirrorPlanner.GetRelativeSubdirectory(pattern, mirrorRoot)
            : string.Empty;
        var name = Path.GetFileNameWithoutExtension(pattern);
        var placeholder = name.IndexOf('%');
        if (placeholder >= 0)
        {
            name = name[..placeholder];
        }

        name = name.TrimEnd('_', '-', '.');
        if (name.Length == 0)
        {
            name = "sequence";
        }

        return OutputMirrorPlanner.BuildOutputPath(
            baseDirectory,
            relative,
            name + SelectedSequenceCodec.Extension);
    }

    private string ResolveBaseOutputDirectory(string sourcePath)
    {
        var resolution = ResolveOutputDirectory(sourcePath);
        outputDirectoryWarning = resolution.Warning;
        return resolution.Directory;
    }

    private static string OutputExtensionFor(string sourcePath)
    {
        var extension = Path.GetExtension(sourcePath);
        return string.IsNullOrEmpty(extension) ? ".mkv" : extension;
    }

    private void UpdateMirrorState()
    {
        try
        {
            var paths = Files.Select(file => file.FullPath).ToList();
            var resolution = ResolveOutputDirectory(paths.FirstOrDefault());
            outputDirectoryWarning = resolution.Warning;
            var analysis = OutputMirrorPlanner.Analyze(paths, resolution.Directory);
            mirrorRoot = analysis.Root;

            CanMirrorOutput = analysis.CanMirror && analysis.HasNestedSources;
            MirrorHint = resolution.Warning
                ?? (resolution.Source is OutputDirectorySource.SourceDirectory
                    or OutputDirectorySource.FallbackSourceDirectory
                    ? "使用源文件目录：每个文件输出到各自所在文件夹。"
                    : DescribeMirror(analysis));
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            mirrorRoot = null;
            CanMirrorOutput = false;
            MirrorHint = "路径无效，无法计算输出位置：" + exception.Message;
        }

        updatingMirrorDefaults = true;
        try
        {
            if (!CanMirrorOutput)
            {
                PreserveSubdirectories = false;
            }
            else if (!mirrorPreferenceSetByUser)
            {
                PreserveSubdirectories = true;
            }
        }
        finally
        {
            updatingMirrorDefaults = false;
        }
    }

    private static string DescribeMirror(MirrorRootAnalysis analysis)
    {
        return analysis.Reason switch
        {
            MirrorDisabledReason.NoSources => "导入文件后可保留源目录结构。",
            MirrorDisabledReason.NoCommonRoot => "源文件不在同一盘符或共享，已改为扁平输出。",
            MirrorDisabledReason.RootIsFileSystemRoot => "公共根是盘符或共享根，已改为扁平输出。",
            MirrorDisabledReason.OutputInsideSourceTree => "输出目录位于源目录树内，已改为扁平输出以避免覆盖源文件。",
            MirrorDisabledReason.SourcesAreFlat => "源文件都在同一层，无需保留子目录。",
            _ => $"镜像根：{analysis.Root}，输出按相对路径写入设置页的输出目录。",
        };
    }

    private void UpdateSequencePattern()
    {
        if (SelectedOperation.Operation != OtherOperation.ImageSequence)
        {
            return;
        }

        var first = Files.FirstOrDefault();
        if (first is not null
            && ImageSequenceJobBuilder.TryCreatePattern(first.FullPath, out var pattern, out var startNumber))
        {
            SequencePattern = pattern;
            SequenceStartNumber = startNumber;
        }
    }

    private void OnFilesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            probedPaths.Clear();
            mediaInfos.Clear();
            jobRows.Clear();
        }

        if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is not null)
        {
            foreach (var item in e.NewItems)
            {
                if (item is MediaFileRowViewModel row && probedPaths.Add(row.FullPath))
                {
                    _ = ProbeAsync(row);
                }
            }
        }

        UpdateSequencePattern();
        UpdateMirrorState();
        RefreshRemuxTracks();
        EnqueueCommand.NotifyCanExecuteChanged();
        UpdateCommandPreview();
    }

    private async Task ProbeAsync(MediaFileRowViewModel row)
    {
        try
        {
            var info = await mediaProbe.ProbeAsync(row.FullPath);
            dispatcher.TryEnqueue(() => ApplyProbe(row, info));
        }
        catch (Exception exception)
        {
            dispatcher.TryEnqueue(() =>
            {
                row.DurationText = "—";
                row.CodecText = "探测失败";
                row.StatusText = "探测失败";
                StatusMessage = $"无法探测 {row.FileName}：{exception.Message}";
            });
        }
    }

    private void ApplyProbe(MediaFileRowViewModel row, MediaInfo info)
    {
        mediaInfos[row.FullPath] = info;
        row.DurationText = FormatDuration(info.Duration);

        var stream = info.Streams?.FirstOrDefault();
        if (stream is null)
        {
            row.CodecText = string.IsNullOrWhiteSpace(info.FormatName) ? "—" : info.FormatName;
            row.StatusText = "待处理";
        }
        else
        {
            row.CodecText = $"{KindLabel(stream.Kind)} · {stream.CodecName}";
            row.StatusText = "待处理";
        }

        if (string.Equals(Files.FirstOrDefault()?.FullPath, row.FullPath, StringComparison.OrdinalIgnoreCase))
        {
            RefreshRemuxTracks();
        }

        UpdateCommandPreview();
    }

    /// <summary>
    /// Lists the video/audio/subtitle streams of the first imported file for the remux track picker.
    /// Explicit indexes apply to every queued file; enqueue validates that each file has them.
    /// </summary>
    private void RefreshRemuxTracks()
    {
        var previous = RemuxTracks
            .Where(track => track.IsSelected)
            .Select(track => track.StreamIndex)
            .ToHashSet();
        var first = Files.FirstOrDefault();
        if (first is null
            || !mediaInfos.TryGetValue(first.FullPath, out var info)
            || info.Streams is not { } streams)
        {
            RemuxTracks = [];
            RemuxTrackSummary = "探测首个文件后可逐轨选择。";
            return;
        }

        var tracks = streams
            .Where(stream => stream.Kind is MediaStreamKind.Video or MediaStreamKind.Audio or MediaStreamKind.Subtitle)
            .OrderBy(stream => stream.Index)
            .Select(stream => new RemuxTrackOption(stream.Index, stream.Kind, stream.CodecName, stream.Language))
            .ToList();

        foreach (var track in tracks)
        {
            if (previous.Count > 0)
            {
                track.IsSelected = previous.Contains(track.StreamIndex);
            }

            track.PropertyChanged += (_, _) => UpdateCommandPreview();
        }

        RemuxTracks = tracks;
        OnPropertyChanged(nameof(CanUseExplicitTracks));
        RemuxTrackSummary = tracks.Count == 0
            ? "首个文件中没有可选轨道。"
            : $"首个文件的 {tracks.Count} 条轨道；勾选会应用到批次中的每个文件。";
    }

    private static string KindLabel(MediaStreamKind kind) => kind switch
    {
        MediaStreamKind.Video => "视频",
        MediaStreamKind.Audio => "音频",
        MediaStreamKind.Image => "图像",
        MediaStreamKind.Subtitle => "字幕",
        MediaStreamKind.Data => "数据",
        MediaStreamKind.Attachment => "附件",
        _ => "流",
    };

    private void OnJobProgressChanged(object? sender, JobProgress progress)
    {
        dispatcher.TryEnqueue(() => ApplyJobProgress(progress));
    }

    private void ApplyJobProgress(JobProgress progress)
    {
        if (!jobRows.TryGetValue(progress.JobId, out var rows))
        {
            return;
        }

        foreach (var row in rows)
        {
            row.Percent = Math.Clamp(progress.Percent, 0, 100);
            row.StatusText = progress.State switch
            {
                JobState.Pending or JobState.Probing or JobState.Queued => "已入队",
                JobState.Running => progress.Speed > 0 ? $"处理中 {progress.Speed:0.0}×" : "处理中",
                JobState.Completed => "完成",
                JobState.Failed => "失败",
                JobState.Cancelled => "已取消",
                JobState.Skipped => "跳过",
                _ => row.StatusText,
            };
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CommandPreview):
            case nameof(OutputPreviews):
            case nameof(ErrorTitle):
            case nameof(ErrorMessage):
            case nameof(ErrorSeverity):
            case nameof(IsErrorOpen):
            case nameof(SubtitlePanelVisibility):
            case nameof(RemuxPanelVisibility):
            case nameof(SequencePanelVisibility):
            case nameof(RepairPanelVisibility):
            case nameof(MetadataPanelVisibility):
            case nameof(TrimOptionsVisibility):
            case nameof(CanUseFastStart):
            case nameof(CanUseExplicitTracks):
            case nameof(RemuxTypeSelectionVisibility):
            case nameof(RemuxTrackListVisibility):
            case nameof(RemuxTrackSummary):
            case nameof(CurrentFileFilterText):
            case nameof(CurrentFileTypeFilters):
                return;
            case nameof(IsBusy):
                EnqueueCommand.NotifyCanExecuteChanged();
                return;
        }

        if (e.PropertyName == nameof(SelectedOperation))
        {
            UpdateSequencePattern();
        }

        UpdateCommandPreview();
    }

    private void UpdateCommandPreview()
    {
        try
        {
            if (Files.Count == 0)
            {
                OutputPreviews = [];
                CommandPreview = "添加文件后在这里预览 ffmpeg 命令。";
                return;
            }

            var rows = Files.ToList();
            var jobs = BuildJobs(rows);
            OutputPreviews = BuildOutputPreviews(rows);
            var preview = jobs.Count == 0
                ? "没有可预览的命令。"
                : "ffmpeg " + string.Join(" ", jobs[0].Plan.Arguments.Select(QuoteArgument));
            if (outputDirectoryWarning is { } outputWarning)
            {
                preview += "\n# " + outputWarning;
            }

            CommandPreview = preview;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or NotSupportedException)
        {
            CommandPreview = "参数无效：" + exception.Message;
            try
            {
                OutputPreviews = BuildOutputPreviews(Files.ToList());
            }
            catch (Exception)
            {
                OutputPreviews = [];
            }
        }
    }

    private IReadOnlyList<OutputPreviewItem> BuildOutputPreviews(IReadOnlyList<MediaFileRowViewModel> rows)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        if (SelectedOperation.Operation == OtherOperation.ImageSequence)
        {
            var pattern = ResolveSequencePattern();
            if (pattern is null)
            {
                return [];
            }

            return
            [
                new OutputPreviewItem(
                    pattern,
                    RelativeFor(pattern),
                    BuildSequenceOutputPath(pattern)),
            ];
        }

        if (SelectedOperation.Operation == OtherOperation.Subtitle && EnableSubtitleMerge)
        {
            var output = BuildOutputPath(rows[0].FullPath, "_merged", ".mkv");
            return [new OutputPreviewItem($"合并 {rows.Count} 个字幕文件", RelativeFor(rows[0].FullPath), output)];
        }

        var items = new List<OutputPreviewItem>(rows.Count);
        foreach (var row in rows)
        {
            var (suffix, extension) = OutputSuffixFor(row.FullPath);
            items.Add(new OutputPreviewItem(
                row.FullPath,
                RelativeFor(row.FullPath),
                BuildOutputPath(row.FullPath, suffix, extension)));
        }

        return items;
    }

    private (string Suffix, string Extension) OutputSuffixFor(string sourcePath) =>
        SelectedOperation.Operation switch
        {
            OtherOperation.Subtitle => (
                EnableSubtitleTrim ? "_cut" : "_sub",
                SubtitleFormatCatalog.GetExtension(SelectedSubtitleFormat.Format)),
            OtherOperation.Remux => ("_remux", SelectedRemuxContainer.Container.Extension),
            OtherOperation.Repair => ("_fixed", OutputExtensionFor(sourcePath)),
            OtherOperation.Metadata => ("_tagged", OutputExtensionFor(sourcePath)),
            _ => ("", OutputExtensionFor(sourcePath)),
        };

    private string RelativeFor(string sourcePath) =>
        PreserveSubdirectories && CanMirrorOutput && mirrorRoot is not null
            ? OutputMirrorPlanner.GetRelativeSubdirectory(sourcePath, mirrorRoot)
            : string.Empty;

    private Visibility PanelVisibility(OtherOperation operation) =>
        SelectedOperation.Operation == operation ? Visibility.Visible : Visibility.Collapsed;

    private static string FormatDuration(TimeSpan? duration)
    {
        if (duration is not { } value || value <= TimeSpan.Zero)
        {
            return "—";
        }

        return value.TotalHours >= 1
            ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}"
            : $"{value.Minutes}:{value.Seconds:00}";
    }

    private static string QuoteArgument(string argument) =>
        argument.Contains(' ') || argument.Contains('"')
            ? "\"" + argument.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : argument;

    partial void OnSelectedOperationChanged(OtherOperationOption value)
    {
        OnPropertyChanged(nameof(SubtitlePanelVisibility));
        OnPropertyChanged(nameof(RemuxPanelVisibility));
        OnPropertyChanged(nameof(SequencePanelVisibility));
        OnPropertyChanged(nameof(RepairPanelVisibility));
        OnPropertyChanged(nameof(MetadataPanelVisibility));
        OnPropertyChanged(nameof(CurrentFileFilterText));
        OnPropertyChanged(nameof(CurrentFileTypeFilters));
        UpdateSequencePattern();
        RefreshRemuxTracks();
        UpdateCommandPreview();
    }

    partial void OnSelectedRemuxContainerChanged(RemuxContainerOption value)
    {
        OnPropertyChanged(nameof(CanUseFastStart));
        if (!value.Container.SupportsFastStart && FastStart)
        {
            FastStart = false;
        }

        var isMp4Family = RemuxContainerCatalog.IsMp4Family(value.Container.Extension);
        if (isMp4Family)
        {
            // MP4/MOV cannot hold text subtitle streams with -c copy.
            if (KeepSubtitles)
            {
                KeepSubtitles = false;
            }

            foreach (var track in RemuxTracks.Where(track => track.IsSubtitle && track.IsSelected))
            {
                track.IsSelected = false;
            }
        }
        else if (remuxContainerIsMp4Family && !UseExplicitTrackSelection && !KeepSubtitles)
        {
            // Leaving MP4/MOV restores the default: subtitles are kept.
            KeepSubtitles = true;
        }

        remuxContainerIsMp4Family = isMp4Family;
    }

    partial void OnUseExplicitTrackSelectionChanged(bool value)
    {
        OnPropertyChanged(nameof(RemuxTypeSelectionVisibility));
        OnPropertyChanged(nameof(RemuxTrackListVisibility));
    }

    partial void OnEnableSubtitleTrimChanged(bool value) =>
        OnPropertyChanged(nameof(TrimOptionsVisibility));

    partial void OnPreserveSubdirectoriesChanged(bool value)
    {
        if (!updatingMirrorDefaults)
        {
            mirrorPreferenceSetByUser = true;
        }
    }

    protected override void OnLocalOutputPathChanged()
    {
        UpdateMirrorState();
        UpdateCommandPreview();
    }

    protected override void OnOutputPathModeChanged() => OnLocalOutputPathChanged();

    protected override void OnGlobalOutputPathChanged() => OnLocalOutputPathChanged();
}
