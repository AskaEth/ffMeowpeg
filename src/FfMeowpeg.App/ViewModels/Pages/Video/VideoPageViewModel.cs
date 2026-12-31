using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FfMeowpeg.App.Services;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Diagnostics;
using FfMeowpeg.Core.Encoders;
using FfMeowpeg.Core.Media;
using FfMeowpeg.Core.Video;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FfMeowpeg.App.ViewModels.Pages.Video;

public sealed record SelectOption<T>(T Value, string Label);

public sealed partial class VideoPageViewModel : MediaPageViewModelBase
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    private readonly IJobQueue queue;
    private readonly IProgressAggregator aggregator;
    private readonly IOutputPlanner outputPlanner;
    private readonly IProcessRunner processRunner;
    private readonly MediaToolchain toolchain;
    private readonly DispatcherQueue dispatcher;
    private readonly SemaphoreSlim probeGate = new(4);
    private readonly HashSet<string> knownPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> reservedOutputs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, string> reservedByJob = [];
    private readonly Dictionary<VideoFileItem, CancellationTokenSource> probeCancellations = [];

    private IReadOnlyList<SelectOption<VideoEncoder>> encoderOptions;
    private Dictionary<VideoEncoder, HardwareEncoderProbeResult> encoderCapabilities = [];
    private IReadOnlyDictionary<VideoEncoder, EncoderCapability> encoderSelectionCapabilities =
        new Dictionary<VideoEncoder, EncoderCapability>();
    private MirrorPlan mirrorPlan = new(null, false, MirrorDisabledReason.NoFiles, false, null);
    private int previewVersion;
    private OutputPlanRequest? pendingPreviewRequest;
    private Task<OutputPlan>? pendingPreviewPlan;
    private bool preserveStructureTouched;
    private bool updatingStructure;
    private bool batchUpdating;
    private bool hardwareProbeCompleted;
    private bool hardwareProbeFailed;
    private int pendingProbes;
    private string? outputDirectoryWarning;
    private bool outputUsesSourceDirectory;
    private readonly HashSet<VideoFileItem> tenBitSources = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HardwareDetailsVisibility))]
    private string hardwareDetails = string.Empty;

    public Visibility HardwareDetailsVisibility =>
        HardwareDetails.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public VideoPageViewModel(
        IJobQueue queue,
        IProgressAggregator aggregator,
        IOutputPlanner outputPlanner,
        IProcessRunner processRunner,
        MediaToolchain toolchain,
        ISettingsService settingsService,
        DispatcherQueue dispatcher)
        : base(
            settingsService,
            "视频",
            "转码、压缩、裁剪和滤镜",
            "\uE714",
            "尚未导入视频",
            "拖入视频或文件夹。即使没有扩展名，也会用 FFprobe 识别视频流。",
            "选择视频")
    {
        this.queue = queue ?? throw new ArgumentNullException(nameof(queue));
        this.aggregator = aggregator ?? throw new ArgumentNullException(nameof(aggregator));
        this.outputPlanner = outputPlanner ?? throw new ArgumentNullException(nameof(outputPlanner));
        this.processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        this.toolchain = toolchain ?? throw new ArgumentNullException(nameof(toolchain));
        this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        encoderOptions = BuildEncoderOptions();
        ContainerOptions = VideoContainers.All
            .Select(container => new SelectOption<VideoContainer>(container, VideoContainers.DisplayName(container)))
            .ToArray();
        BrandOptions = VideoBrandPresets.All
            .Select(preset => new SelectOption<VideoBrand>(preset.Brand, preset.DisplayName))
            .ToArray();
        SpeedOptions =
        [
            new(VideoSpeed.Fast, "快速"),
            new(VideoSpeed.Balanced, "均衡"),
            new(VideoSpeed.Quality, "高质量（更慢）"),
        ];
        BitDepthOptions =
        [
            new(VideoBitDepthMode.Auto, "自动（跟随源）"),
            new(VideoBitDepthMode.Eight, "8bit"),
            new(VideoBitDepthMode.Ten, "10bit"),
        ];
        AudioOptions =
        [
            new(VideoAudioMode.Copy, "复制原始音轨"),
            new(VideoAudioMode.Aac128, "AAC 128k"),
            new(VideoAudioMode.Aac192, "AAC 192k"),
            new(VideoAudioMode.Aac320, "AAC 320k"),
            new(VideoAudioMode.Opus192, "Opus 192k（WebM）"),
            new(VideoAudioMode.Remove, "移除音轨"),
        ];
        DenoiseOptions =
        [
            new(VideoDenoise.Off, "关闭"),
            new(VideoDenoise.Light, "轻度"),
            new(VideoDenoise.Medium, "中度"),
            new(VideoDenoise.Strong, "强力"),
        ];
        SharpenOptions =
        [
            new(VideoSharpen.Off, "关闭"),
            new(VideoSharpen.Light, "轻度"),
            new(VideoSharpen.Medium, "中度"),
            new(VideoSharpen.Strong, "强力"),
        ];
        RotationOptions =
        [
            new(VideoRotation.None, "不旋转"),
            new(VideoRotation.Clockwise90, "顺时针 90°"),
            new(VideoRotation.CounterClockwise90, "逆时针 90°"),
            new(VideoRotation.Rotate180, "旋转 180°"),
            new(VideoRotation.FlipHorizontal, "水平翻转"),
            new(VideoRotation.FlipVertical, "垂直翻转"),
        ];
        HdrOptions =
        [
            new(VideoHdrMode.Auto, "自动识别 HDR"),
            new(VideoHdrMode.Preserve, "强制保留 HDR"),
            new(VideoHdrMode.TonemapToSdr, "HDR → SDR（tonemap）"),
        ];

        Files.CollectionChanged += OnFilesChanged;
        aggregator.JobProgressChanged += OnJobProgressChanged;

        SelectedBrand = BrandOptions[0];
        ConfigureQuickPresets();
        RefreshMirror();
        _ = ProbeHardwareEncodersAsync();
    }

    private IEnumerable<VideoFileItem> Items => Files.Cast<VideoFileItem>();

    public override IRelayCommand StartCommand => StartBatchCommand;

    /// <summary>
    /// Encoder choices: “自动（推荐）” first, then the static table. Starts with the full table so a slow
    /// probe never delays the page, then narrows to the encoders this machine really runs once the trial
    /// encodes finish. CPU encoders are never hidden.
    /// </summary>
    public IReadOnlyList<SelectOption<VideoEncoder>> EncoderOptions => encoderOptions;

    /// <summary>
    /// One-line explanation of what “自动” currently resolves to, or a probing note while verdicts are
    /// still on their way. Empty for a manual choice, whose label already says everything.
    /// </summary>
    public string AutoEncoderHint
    {
        get
        {
            if (SelectedEncoder?.Value != VideoEncoder.Auto)
            {
                return string.Empty;
            }

            if (!hardwareProbeCompleted)
            {
                // The policy itself already falls back to libx265 while verdicts are missing, so the hint
                // must say the same thing the preview and the queue will do.
                return "正在检测硬件编码器；探测完成前暂用 HEVC · libx265（CPU），完成后会自动切换到可用硬件。";
            }

            if (hardwareProbeFailed)
            {
                return "硬件编码器探测失败，暂时使用 HEVC · libx265（CPU）；可手动选择其他编码器。";
            }

            var selection = CurrentAutoSelection();
            return $"已自动选择：{VideoEncoders.Get(selection.Encoder).DisplayName} — {selection.Reason}";
        }
    }

    public Visibility AutoEncoderHintVisibility =>
        SelectedEncoder?.Value == VideoEncoder.Auto ? Visibility.Visible : Visibility.Collapsed;

    public IReadOnlyList<SelectOption<VideoContainer>> ContainerOptions { get; }

    public IReadOnlyList<SelectOption<VideoBrand>> BrandOptions { get; }

    public IReadOnlyList<SelectOption<VideoSpeed>> SpeedOptions { get; }

    public IReadOnlyList<SelectOption<VideoBitDepthMode>> BitDepthOptions { get; }

    public IReadOnlyList<SelectOption<VideoAudioMode>> AudioOptions { get; }

    public IReadOnlyList<SelectOption<VideoDenoise>> DenoiseOptions { get; }

    public IReadOnlyList<SelectOption<VideoSharpen>> SharpenOptions { get; }

    public IReadOnlyList<SelectOption<VideoRotation>> RotationOptions { get; }

    public IReadOnlyList<SelectOption<VideoHdrMode>> HdrOptions { get; }

    /// <summary>Start stays disabled until every row has a probe result; Auto bit depth / HDR needs it.</summary>
    public bool CanStartBatch => pendingProbes == 0 && Items.Any(file => file.Probe is not null && !file.IsRunning);

    public override string FileCountText => pendingProbes > 0
        ? $"{Files.Count} 个文件 · {pendingProbes} 个探测中"
        : $"{Files.Count} 个文件";

    public Visibility CropFieldsVisibility => CropEnabled ? Visibility.Visible : Visibility.Collapsed;

    public Visibility SelectedFileVisibility => SelectedFile is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility NoSelectionVisibility => SelectedFile is null ? Visibility.Visible : Visibility.Collapsed;

    public string MirrorHint => outputDirectoryWarning
        ?? (outputUsesSourceDirectory
            ? "使用源文件目录：每个文件输出到各自所在文件夹。"
            : mirrorPlan.Reason switch
            {
                MirrorDisabledReason.None when mirrorPlan.CanMirror => $"保留子文件夹结构：输出目录下按 {mirrorPlan.MirrorRoot} 的相对路径归档。",
                MirrorDisabledReason.NoFiles => "导入文件后自动计算镜像根目录。",
                MirrorDisabledReason.SourcesAreFlat => "文件都在同一目录，无需保留子文件夹结构。",
                MirrorDisabledReason.DisabledByUser => "已关闭：所有输出平铺在输出目录。",
                _ => mirrorPlan.Message ?? string.Empty,
            });

    public bool MirrorToggleEnabled =>
        mirrorPlan.HasNestedSources
        && mirrorPlan.MirrorRoot is not null
        && mirrorPlan.Reason != MirrorDisabledReason.OutputInsideSourceTree;

    /// <summary>AV1 accepts CRF/CQ up to 63; the H.264/HEVC families stop at 51.</summary>
    public double MaxQuality => SelectedEncoder?.Value is VideoEncoder.NvencAv1
        or VideoEncoder.AmfAv1
        or VideoEncoder.QsvAv1
        or VideoEncoder.SvtAv1
        or VideoEncoder.Vp9
        ? 63
        : 51;

    public string SelectedBrandDescription => SelectedBrand is { } option
        ? VideoBrandPresets.Get(option.Value).Description
        : string.Empty;

    [ObservableProperty]
    private string outputNameTemplate = "{name}_ffmeowpeg";

    [ObservableProperty]
    private bool preserveFolderStructure = true;

    [ObservableProperty]
    private SelectOption<VideoBrand>? selectedBrand;

    [ObservableProperty]
    private SelectOption<VideoEncoder>? selectedEncoder;

    [ObservableProperty]
    private SelectOption<VideoSpeed>? selectedSpeed;

    [ObservableProperty]
    private SelectOption<VideoContainer>? selectedContainer;

    [ObservableProperty]
    private SelectOption<VideoBitDepthMode>? selectedBitDepth;

    [ObservableProperty]
    private SelectOption<VideoAudioMode>? selectedAudio;

    [ObservableProperty]
    private SelectOption<VideoDenoise>? selectedDenoise;

    [ObservableProperty]
    private SelectOption<VideoSharpen>? selectedSharpen;

    private double quality = 24;

    public double Quality
    {
        get => quality;
        set
        {
            if (!quality.Equals(value))
            {
                UseHevcCompression = false;
                SetProperty(ref quality, value);
            }
        }
    }

    [ObservableProperty]
    private double scaleWidth = double.NaN;

    [ObservableProperty]
    private double scaleHeight = double.NaN;

    [ObservableProperty]
    private bool cropEnabled;

    [ObservableProperty]
    private double cropWidth = double.NaN;

    [ObservableProperty]
    private double cropHeight = double.NaN;

    [ObservableProperty]
    private double cropX;

    [ObservableProperty]
    private double cropY;

    [ObservableProperty]
    private double frameRate = double.NaN;

    [ObservableProperty]
    private SelectOption<VideoRotation>? selectedRotation;

    [ObservableProperty]
    private bool deinterlace;

    [ObservableProperty]
    private SelectOption<VideoHdrMode>? selectedHdr;

    [ObservableProperty]
    private double gop = double.NaN;

    [ObservableProperty]
    private double bFrames = double.NaN;

    [ObservableProperty]
    private double referenceFrames = double.NaN;

    [ObservableProperty]
    private double lookaheadFrames = double.NaN;

    [ObservableProperty]
    private double maxBitrateKbps = double.NaN;

    [ObservableProperty]
    private double bufferSizeKbps = double.NaN;

    [ObservableProperty]
    private string profileOverride = string.Empty;

    [ObservableProperty]
    private string levelOverride = string.Empty;

    [ObservableProperty]
    private string pixelFormatOverride = string.Empty;

    [ObservableProperty]
    private string encoderPrivateParameters = string.Empty;

    [ObservableProperty]
    private string extraVideoFilters = string.Empty;

    [ObservableProperty]
    private string extraArguments = string.Empty;

    public VideoFileItem? SelectedFile => SelectedRow as VideoFileItem;

    [ObservableProperty]
    private string commandPreview = string.Empty;

    [ObservableProperty]
    private bool isInfoBarOpen;

    [ObservableProperty]
    private string infoBarTitle = string.Empty;

    [ObservableProperty]
    private string infoBarMessage = string.Empty;

    [ObservableProperty]
    private InfoBarSeverity severity = InfoBarSeverity.Informational;

    public override int AddFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var added = 0;
        batchUpdating = true;
        try
        {
            foreach (var path in NormalizeInputPaths(paths))
            {
                if (!knownPaths.Add(path))
                {
                    continue;
                }

                var item = new VideoFileItem(path) { StatusText = "探测中…", IsProbing = true };
                pendingProbes++;
                Files.Add(item);
                var cancellation = new CancellationTokenSource();
                probeCancellations[item] = cancellation;
                _ = ProbeFileAsync(item, cancellation.Token);
                added++;
            }
        }
        finally
        {
            batchUpdating = false;
        }

        if (added > 0)
        {
            RefreshMirror();
            UpdateStartState();
            StatusMessage = $"已添加 {added} 个文件。";
        }

        return added;
    }


    public void SetOutputDirectory(string path) => OutputDirectory = path;

    public void ReportInfo(string message) => StatusMessage = message;

    public override void ReportError(string message) => ShowInfoBar("提示", message, InfoBarSeverity.Error);

    public void CloseInfoBar() => IsInfoBarOpen = false;

    [RelayCommand(CanExecute = nameof(CanStartBatch))]
    private void StartBatch()
    {
        CloseInfoBar();

        if (pendingProbes > 0)
        {
            ShowInfoBar("仍在读取媒体信息", "请等待所有文件的探测完成后再开始。", InfoBarSeverity.Informational);
            return;
        }

        VideoSettings settings;
        try
        {
            settings = CreateSettings();
        }
        catch (VideoConfigurationException exception)
        {
            ShowInfoBar("参数无效", exception.Message, InfoBarSeverity.Error);
            return;
        }

        if (DescribeTenBitProblem(settings) is { } tenBitProblem)
        {
            ShowInfoBar("位深不可用", tenBitProblem, InfoBarSeverity.Error);
            return;
        }

        var failed = 0;
        string? firstError = null;
        var ready = new List<VideoFileItem>();

        foreach (var file in Items.ToList())
        {
            if (IsJobActive(file.JobId))
            {
                continue;
            }

            if (file.ProbeFailed)
            {
                failed++;
                firstError ??= ProbeFailureText.DescribeFile(file.FileName, file.ProbeSummary);
                file.StatusText = "探测失败";
                continue;
            }

            if (file.Probe is null)
            {
                failed++;
                firstError ??= $"{file.FileName}：媒体信息尚未就绪。";
                continue;
            }

            ready.Add(file);
        }

        var extension = VideoContainers.Extension(settings.Container);
        var template = string.IsNullOrWhiteSpace(OutputNameTemplate) ? "{name}_ffmeowpeg" : OutputNameTemplate.Trim();

        IReadOnlyList<OutputPlan> plans;
        try
        {
            var requests = new List<OutputPlanRequest>(ready.Count);
            string? outputWarning = null;
            foreach (var file in ready)
            {
                var resolution = ResolveOutputDirectory(file.FullPath);
                outputWarning ??= resolution.Warning;
                requests.Add(new OutputPlanRequest(
                    file.FullPath,
                    OutputMirror.BuildOutputDirectory(file.FullPath, resolution.Directory, mirrorPlan),
                    template,
                    extension));
            }

            if (outputWarning is not null)
            {
                ShowInfoBar("输出目录已回退", outputWarning, InfoBarSeverity.Warning);
            }

            plans = VideoOutputPaths.PlanUnique(outputPlanner, requests, reservedOutputs);
        }
        catch (Exception exception)
        {
            // Invalid templates (FormatException), bad directories (ArgumentException) and planner
            // failures all surface here; an uncaught exception would terminate the app.
            ShowInfoBar("无法规划输出路径", exception.Message, InfoBarSeverity.Error);
            return;
        }

        var submitted = 0;
        for (var index = 0; index < ready.Count; index++)
        {
            var file = ready[index];

            try
            {
                var definition = VideoJobBuilder.BuildDefinition(
                    file.FullPath,
                    plans[index].OutputPath,
                    settings,
                    file.Probe);
                var jobId = queue.Enqueue(definition);
                file.JobId = jobId;
                file.Percent = 0;
                file.StatusText = "已排队";
                file.IsRunning = true;

                // Hold the planned path for the lifetime of the job so a later batch cannot reuse it
                // (and its .part) while the queue still owns it.
                var reservedPath = Path.GetFullPath(plans[index].OutputPath);
                reservedOutputs.Add(reservedPath);
                reservedByJob[jobId] = reservedPath;

                submitted++;
            }
            catch (FileNotFoundException exception)
            {
                failed++;
                firstError ??= exception.Message;
                file.StatusText = "无法入队";
            }
            catch (VideoConfigurationException exception)
            {
                failed++;
                firstError ??= $"{file.FileName}：{exception.Message}";
                file.StatusText = "参数错误";
            }
            catch (Exception exception)
            {
                failed++;
                firstError ??= $"{file.FileName}：{exception.Message}";
                file.StatusText = "无法入队";
            }
        }

        if (failed > 0)
        {
            var suffix = failed > 1 ? $"（共 {failed} 个文件失败）" : string.Empty;
            ShowInfoBar("部分文件未能入队", $"{firstError}{suffix}", InfoBarSeverity.Error);
        }

        UpdateStartState();
        StatusMessage = submitted > 0 ? $"已提交 {submitted} 个任务。" : "没有可提交的任务。";
    }

    [RelayCommand]
    private void ResetAdvancedOptions()
    {
        Gop = double.NaN;
        BFrames = double.NaN;
        ReferenceFrames = double.NaN;
        LookaheadFrames = double.NaN;
        MaxBitrateKbps = double.NaN;
        BufferSizeKbps = double.NaN;
        ProfileOverride = string.Empty;
        LevelOverride = string.Empty;
        PixelFormatOverride = string.Empty;
        EncoderPrivateParameters = string.Empty;
        ExtraVideoFilters = string.Empty;
        ExtraArguments = string.Empty;
    }

    protected override void ClearFiles()
    {
        foreach (var file in Items.ToList())
        {
            CancelProbe(file);
        }

        knownPaths.Clear();
        tenBitSources.Clear();
        Files.Clear();
        pendingProbes = 0;
        UpdateStartState();
        StatusMessage = "就绪";
        CloseInfoBar();
    }

    protected override void RemoveRow(MediaFileRowViewModel row)
    {
        var file = (VideoFileItem)row;
        if (file.JobId is { } jobId)
        {
            queue.TryCancel(jobId);
        }

        CancelProbe(file);
        tenBitSources.Remove(file);
        knownPaths.Remove(file.FullPath);
        Files.Remove(file);
    }

    [RelayCommand]
    private void CancelFile(VideoFileItem? file)
    {
        if (file?.JobId is { } jobId)
        {
            queue.TryCancel(jobId);
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (QuickPresets.IsApplying)
        {
            return;
        }

        switch (e.PropertyName)
        {
            // Rebuilding the hardware list can briefly clear the ComboBox before Auto is restored.
            case nameof(SelectedEncoder) when SelectedEncoder is null:
            case nameof(Quality) when UseHevcCompression:
            case nameof(UseHevcCompression):
            case nameof(CompressionOptionsVisibility):
            case nameof(CompressionSummary):
            case nameof(SizeEstimate):
            case nameof(SizeOptionsVisibility):
            case nameof(CanEditQuality):
            case nameof(CommandPreview):
            case nameof(StatusMessage):
            case nameof(IsInfoBarOpen):
            case nameof(InfoBarTitle):
            case nameof(InfoBarMessage):
            case nameof(Severity):
            case nameof(MirrorHint):
            case nameof(MirrorToggleEnabled):
            case nameof(HasFiles):
            case nameof(CanStartBatch):
            case nameof(FileCountText):
            case nameof(EmptyStateVisibility):
            case nameof(DropOverlayVisibility):
            case nameof(CropFieldsVisibility):
            case nameof(EncoderOptions):
            case nameof(MaxQuality):
            case nameof(SelectedBrandDescription):
            case nameof(SelectedFile):
            case nameof(SelectedFileVisibility):
            case nameof(NoSelectionVisibility):
            case nameof(AutoEncoderHint):
            case nameof(AutoEncoderHintVisibility):
                return;
            case nameof(HardwareDetails):
            case nameof(HardwareDetailsVisibility):
            case nameof(IsDropActive):
                return;
            case nameof(SelectedRow):
                OnPropertyChanged(nameof(SelectedFile));
                OnPropertyChanged(nameof(SelectedFileVisibility));
                OnPropertyChanged(nameof(NoSelectionVisibility));
                break;
        }

        RefreshPreview();
    }

    protected override void OnLocalOutputPathChanged() => RefreshMirror();

    protected override void OnOutputPathModeChanged() => RefreshMirror();

    protected override void OnGlobalOutputPathChanged() => RefreshMirror();

    partial void OnPreserveFolderStructureChanged(bool value)
    {
        if (updatingStructure)
        {
            return;
        }

        preserveStructureTouched = true;
        RefreshMirror();
    }

    partial void OnCropEnabledChanged(bool value) => OnPropertyChanged(nameof(CropFieldsVisibility));

    partial void OnSelectedEncoderChanged(SelectOption<VideoEncoder>? value)
    {
        if (value is not null && value.Value != VideoEncoder.Auto)
        {
            UseHevcCompression = false;
        }

        if (value is not null && value.Value != VideoEncoder.LibX264)
        {
            UseTargetSize = false;
        }

        OnPropertyChanged(nameof(MaxQuality));
        NotifyAutoEncoderHint();
    }


    partial void OnSelectedBrandChanged(SelectOption<VideoBrand>? value)
    {
        if (value is null)
        {
            return;
        }

        if (!QuickPresets.IsApplying)
        {
            UseTargetSize = false;
            MaxLongEdge = double.NaN;
            ApplySettings(VideoBrandPresets.Get(value.Value).Settings);
        }

        OnPropertyChanged(nameof(SelectedBrandDescription));
    }

    private void ApplySettings(VideoSettings settings)
    {
        SelectedEncoder = Find(EncoderOptions, settings.Encoder);
        SelectedSpeed = Find(SpeedOptions, settings.Speed);
        SelectedContainer = Find(ContainerOptions, settings.Container);
        SelectedBitDepth = Find(BitDepthOptions, settings.BitDepth);
        SelectedAudio = Find(AudioOptions, settings.Audio);
        SelectedDenoise = Find(DenoiseOptions, settings.Denoise);
        SelectedSharpen = Find(SharpenOptions, settings.Sharpen);
        SelectedRotation = Find(RotationOptions, settings.Rotation);
        SelectedHdr = Find(HdrOptions, settings.Hdr);
        Quality = settings.Quality;
    }

    private static SelectOption<T>? Find<T>(IReadOnlyList<SelectOption<T>> options, T value)
    {
        foreach (var option in options)
        {
            if (EqualityComparer<T>.Default.Equals(option.Value, value))
            {
                return option;
            }
        }

        return options.Count > 0 ? options[0] : null;
    }

    private VideoSettings CreateSettings()
    {
        var encoder = SelectedEncoder;
        var speed = SelectedSpeed;
        var container = SelectedContainer;
        var bitDepth = SelectedBitDepth;
        var audio = SelectedAudio;
        var denoise = SelectedDenoise;
        var sharpen = SelectedSharpen;
        var rotation = SelectedRotation;
        var hdr = SelectedHdr;

        if (encoder is null
            || speed is null
            || container is null
            || bitDepth is null
            || audio is null
            || denoise is null
            || sharpen is null
            || rotation is null
            || hdr is null)
        {
            throw new VideoConfigurationException("参数面板尚未就绪，请稍后再试。");
        }

        VideoCrop? crop = null;
        if (CropEnabled)
        {
            crop = new VideoCrop(
                PositiveInt(CropWidth, "裁剪宽度") ?? 0,
                PositiveInt(CropHeight, "裁剪高度") ?? 0,
                NonNegativeInt(CropX, "裁剪起点 X"),
                NonNegativeInt(CropY, "裁剪起点 Y"));
        }

        var settings = new VideoSettings
        {
            Encoder = encoder.Value,
            Speed = speed.Value,
            Quality = double.IsNaN(Quality) ? 24 : (int)Math.Round(Quality),
            Container = container.Value,
            BitDepth = bitDepth.Value,
            Width = PositiveInt(ScaleWidth, "缩放宽度"),
            Height = PositiveInt(ScaleHeight, "缩放高度"),
            MaxLongEdge = PositiveInt(MaxLongEdge, "最长边"),
            TargetSizeMb = UseTargetSize ? TargetSizeMb : null,
            Crop = crop,
            FrameRate = double.IsNaN(FrameRate) ? null : FrameRate,
            Rotation = rotation.Value,
            Denoise = denoise.Value,
            Sharpen = sharpen.Value,
            Deinterlace = Deinterlace,
            Hdr = hdr.Value,
            Audio = audio.Value,
            Brand = SelectedBrand?.Value ?? VideoBrand.Custom,
            Advanced = new VideoAdvancedSettings
            {
                GopFrames = OptionalInt(Gop),
                BFrames = OptionalInt(BFrames),
                ReferenceFrames = OptionalInt(ReferenceFrames),
                LookaheadFrames = OptionalInt(LookaheadFrames),
                MaxBitrateKbps = OptionalInt(MaxBitrateKbps),
                BufferSizeKbps = OptionalInt(BufferSizeKbps),
                Profile = OptionalText(ProfileOverride),
                Level = OptionalText(LevelOverride),
                PixelFormat = OptionalText(PixelFormatOverride),
                EncoderPrivateParameters = OptionalText(EncoderPrivateParameters),
                ExtraVideoFilters = OptionalText(ExtraVideoFilters),
                ExtraArguments = OptionalText(ExtraArguments),
            },
        };

        // “自动” is a panel concept only: the preview and the queued job both see the concrete encoder.
        return AutoEncoderSelector.ResolveSettings(
            settings,
            encoderSelectionCapabilities,
            sourceNeedsTenBit: AnySourceNeedsTenBit());
    }

    private void RefreshMirror()
    {
        var paths = Items.Select(file => file.FullPath).ToList();
        MirrorPlan current;

        try
        {
            var baseDirectory = ResolveOutputBaseDirectory(paths.Count > 0 ? paths[0] : null);
            var structural = OutputMirror.Analyze(paths, baseDirectory, preserveStructure: true);

            if (!preserveStructureTouched)
            {
                updatingStructure = true;
                try
                {
                    PreserveFolderStructure = structural.CanMirror;
                }
                finally
                {
                    updatingStructure = false;
                }
            }

            current = OutputMirror.Analyze(paths, baseDirectory, PreserveFolderStructure);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            current = new MirrorPlan(
                null,
                false,
                MirrorDisabledReason.NoCommonRoot,
                false,
                "输出目录路径无效，已关闭“保留子文件夹结构”。");
        }

        mirrorPlan = current;

        foreach (var file in Items)
        {
            file.RelativePathText = OutputMirror.GetRelativePath(file.FullPath, mirrorPlan);
        }

        OnPropertyChanged(nameof(MirrorHint));
        OnPropertyChanged(nameof(MirrorToggleEnabled));
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        RefreshCompression();
        QuickPresets.RefreshSelection();
        // Bit-depth/HDR/source changes can flip what Auto resolves to even before a preview exists.
        NotifyAutoEncoderHint();
        _ = UpdateCommandPreviewAsync(++previewVersion);
    }

    private async Task UpdateCommandPreviewAsync(int version)
    {
        try
        {
            var file = SelectedFile ?? Items.FirstOrDefault();
            SizeEstimate = UseTargetSize ? "按每个文件的时长分别估算。单遍编码，实际大小会有偏差。" : string.Empty;
            if (file is null)
            {
                CommandPreview = "导入文件后显示命令预览。";
                return;
            }

            if (file.IsProbing)
            {
                CommandPreview = "正在探测媒体信息…";
                return;
            }

            if (file.ProbeFailed)
            {
                CommandPreview = ProbeFailureText.DescribePreview(file.ProbeSummary);
                return;
            }

            var settings = CreateSettings();
            if (VideoSizeBudget.CalculateKbps(settings, file.Probe) is { } bitrate)
            {
                SizeEstimate = file.Probe?.SizeBytes is { } bytes && bytes < TargetSizeMb * 1_000_000
                    ? "当前文件已小于目标大小，转码后可能变大。"
                    : $"当前文件视频码率约 {bitrate:N0} kbps。单遍估算，实际大小会有偏差。";
            }

            var input = file.FullPath;
            var resolution = ResolveOutputDirectory(input);
            var request = new OutputPlanRequest(
                input,
                OutputMirror.BuildOutputDirectory(input, resolution.Directory, mirrorPlan),
                string.IsNullOrWhiteSpace(OutputNameTemplate) ? "{name}_ffmeowpeg" : OutputNameTemplate.Trim(),
                VideoContainers.Extension(settings.Container));

            // A rename check can take a round trip per candidate on SMB. Share in-flight work
            // across quality changes, but never let an older result replace the current preview.
            if (pendingPreviewRequest != request || pendingPreviewPlan is not { IsCompleted: false })
            {
                pendingPreviewRequest = request;
                pendingPreviewPlan = Task.Run(() => outputPlanner.Plan(request));
            }

            CommandPreview = "正在检查输出文件名…";
            var plan = await pendingPreviewPlan;
            if (version != previewVersion)
            {
                return;
            }

            var preview = FfmpegCommandLine.ToDisplayString(
                VideoJobBuilder.Build(input, plan.OutputPath, settings, file.Probe));
            CommandPreview = resolution.Warning is null ? preview : preview + "\n# " + resolution.Warning;
        }
        catch (Exception exception)
        {
            if (version != previewVersion)
            {
                return;
            }

            if (UseTargetSize)
            {
                SizeEstimate = exception.Message;
            }

            CommandPreview = $"当前参数无法生成命令：{exception.Message}";
        }
    }

    private string ResolveOutputBaseDirectory(string? firstInputPath)
    {
        var resolution = ResolveOutputDirectory(firstInputPath);
        outputDirectoryWarning = resolution.Warning;
        outputUsesSourceDirectory = resolution.Source is OutputDirectorySource.SourceDirectory
            or OutputDirectorySource.FallbackSourceDirectory;
        return resolution.Directory;
    }

    /// <summary>
    /// Runs the hardware trial encodes in the background: the page opens with the full encoder list and is
    /// narrowed down when the verdicts arrive, so a slow GPU probe never blocks the UI.
    /// </summary>
    private async Task ProbeHardwareEncodersAsync()
    {
        try
        {
            var hardwareProbe = new HardwareEncoderProbe(processRunner, toolchain.FfmpegExecutable);
            var results = await hardwareProbe.ProbeHardwareAsync().ConfigureAwait(false);
            Post(() => ApplyHardwareCapabilities(results));
        }
        catch (Exception exception)
        {
            // A probe crash must not take the page down; showing everything is the documented fallback.
            Post(() =>
            {
                hardwareProbeCompleted = true;
                hardwareProbeFailed = true;
                NotifyAutoEncoderHint();
                ShowInfoBar(
                    "硬件编码器探测失败",
                    $"无法完成试编码探测（{exception.Message}），继续显示全部编码器。",
                    InfoBarSeverity.Warning);
            });
        }
    }

    private void ApplyHardwareCapabilities(IReadOnlyList<HardwareEncoderProbeResult> results)
    {
        hardwareProbeCompleted = true;
        hardwareProbeFailed = false;
        encoderCapabilities = results.ToDictionary(result => result.Encoder, result => result);
        encoderSelectionCapabilities = results.ToDictionary(
            result => result.Encoder,
            result => new EncoderCapability(result.IsAvailable, result.TenBitAvailable));

        var current = SelectedEncoder?.Value;

        encoderOptions = BuildEncoderOptions();
        OnPropertyChanged(nameof(EncoderOptions));

        // Replacing ItemsSource can drop the ComboBox selection (the TwoWay binding then writes null back),
        // and even a surviving selection is a stale instance, because a label may now say "仅 8bit". Always
        // assign an option from the new list: the same encoder when it survived, otherwise a CPU encoder.
        // Auto always survives, because its entry does not depend on any probe verdict.
        SelectedEncoder = encoderOptions.FirstOrDefault(option => option.Value == current)
            ?? encoderOptions.FirstOrDefault(option => option.Value == VideoEncoder.LibX265)
            ?? encoderOptions.FirstOrDefault();

        // A manual hardware choice can be hidden by the probe. Fall back to libx265 as before and say so;
        // never rewrite the user's manual choice into Auto, which they did not ask for.
        var failedManualChoice = current is { } requested
            && requested != VideoEncoder.Auto
            && SelectedEncoder?.Value != requested
                ? VideoEncoders.Get(requested)
                : null;

        var hidden = results.Where(result => !result.IsAvailable).ToArray();
        if (hidden.Length == 0)
        {
            HardwareDetails = string.Empty;
        }

        if (failedManualChoice is not null)
        {
            StatusMessage =
                $"所选编码器 {failedManualChoice.DisplayName} 在本机不可用，"
                + $"已回退到 {SelectedEncoder?.Label ?? "CPU 编码器"}。";
        }

        // Verdicts change what Auto resolves to, but the ComboBox selection itself may stay value-equal
        // (SelectOption is a record), so no property change would refresh the command preview. Refresh both
        // the hint line and the preview deterministically; RefreshPreview starts with NotifyAutoEncoderHint.
        RefreshPreview();

        if (hidden.Length == 0)
        {
            return;
        }

        // Keep potentially long driver diagnostics inside the scrollable parameters pane.
        var reasons = hidden
            .GroupBy(result => result.Diagnostic ?? "试编码未通过")
            .Select(group =>
                $"• {string.Join("、", group.Select(result => VideoEncoders.Get(result.Encoder).DisplayName))}"
                + $"：{group.Key}");

        HardwareDetails = $"已隐藏 {hidden.Length} 个不可用的硬件编码器。\n" + string.Join("\n", reasons);
    }

    /// <summary>
    /// Builds the encoder list: “自动（推荐）” first, then every CPU encoder plus the hardware encoders the
    /// probe did not hide. Keeping Auto outside <see cref="VideoEncoders.All"/> means it can never reach
    /// the job builder.
    /// </summary>
    private IReadOnlyList<SelectOption<VideoEncoder>> BuildEncoderOptions()
    {
        var options = new List<SelectOption<VideoEncoder>>(VideoEncoders.All.Count + 1)
        {
            new(VideoEncoder.Auto, AutoEncoderSelector.AutoDisplayName),
        };

        options.AddRange(VideoEncoders.All
            .Where(definition => !definition.IsHardware
                || !encoderCapabilities.TryGetValue(definition.Encoder, out var capability)
                || capability.IsAvailable)
            .Select(definition => new SelectOption<VideoEncoder>(definition.Encoder, EncoderLabel(definition))));

        return options;
    }

    /// <summary>What the panel would resolve “自动” to right now, used for the hint line.</summary>
    private VideoEncoderSelection CurrentAutoSelection()
    {
        var requiresTenBit = AutoEncoderSelector.RequiresTenBit(
            SelectedBitDepth?.Value ?? VideoBitDepthMode.Auto,
            SelectedHdr?.Value ?? VideoHdrMode.Auto,
            AnySourceNeedsTenBit());

        return AutoEncoderSelector.Select(VideoEncoder.Auto, encoderSelectionCapabilities, requiresTenBit);
    }

    /// <summary>
    /// Whether any imported source is 10-bit, so “自动” must not pick hardware that can only encode 8-bit.
    /// </summary>
    private bool AnySourceNeedsTenBit() => tenBitSources.Count > 0;

    private void NotifyAutoEncoderHint()
    {
        OnPropertyChanged(nameof(AutoEncoderHint));
        OnPropertyChanged(nameof(AutoEncoderHintVisibility));
    }

    /// <summary>
    /// Labels the one fact the static table cannot know: AMF 10-bit is gated by the installed driver, so an
    /// otherwise working encoder is marked 8-bit only instead of failing the job later.
    /// </summary>
    private string EncoderLabel(VideoEncoderDefinition definition)
    {
        if (definition.IsHardware
            && definition.SupportsTenBit
            && encoderCapabilities.TryGetValue(definition.Encoder, out var capability)
            && capability.IsAvailable
            && !capability.TenBitAvailable)
        {
            return definition.DisplayName + " · 仅 8bit";
        }

        return definition.DisplayName;
    }

    /// <summary>
    /// Blocks a batch that would ask a hardware encoder for 10-bit output when the trial encode showed it
    /// cannot deliver it; without this the job fails late inside ffmpeg instead of here.
    /// </summary>
    private string? DescribeTenBitProblem(VideoSettings settings)
    {
        if (settings.Hdr == VideoHdrMode.TonemapToSdr)
        {
            return null;
        }

        var definition = VideoEncoders.Get(settings.Encoder);
        if (!definition.IsHardware
            || !definition.SupportsTenBit
            || !encoderCapabilities.TryGetValue(settings.Encoder, out var capability)
            || !capability.IsAvailable
            || capability.TenBitAvailable)
        {
            return null;
        }

        bool resolvesToTenBit;
        try
        {
            resolvesToTenBit = settings.BitDepth == VideoBitDepthMode.Ten
                || Items.Any(file => file.Probe is { } source && VideoJobBuilder.ResolveTenBit(settings, source));
        }
        catch (VideoConfigurationException)
        {
            // A probe without a video stream is reported per file by the normal path; not this guard's job.
            return null;
        }

        return resolvesToTenBit
            ? $"{definition.DisplayName} 在当前显卡/驱动上无法输出 10bit（{capability.Diagnostic ?? "1 帧试编码失败"}）。"
                + "请把位深改为 8bit，或改用其他可用编码器。"
            : null;
    }

    private async Task ProbeFileAsync(VideoFileItem file, CancellationToken cancellationToken)
    {
        try
        {
            await probeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // Queue time is unbounded for large folders. Only time the actual ffprobe process.
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(ProbeTimeout);
                // Video-specific probe: unlike the shared IMediaProbe used by the audio/other pages and
                // the job queue, it rejects documents without a video stream with a probe- log.
                var info = await Task.Run(() =>
                {
                    var videoProbe = new VideoMediaProbe(processRunner, toolchain.FfprobeExecutable);
                    return videoProbe.ProbeAsync(file.FullPath, timeout.Token);
                }, timeout.Token).ConfigureAwait(false);
                Post(() => ApplyProbe(file, info));
            }
            finally
            {
                probeGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            Post(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    file.StatusText = "探测已取消";
                    return;
                }

                file.ProbeFailed = true;
                file.StatusText = "探测超时";
                file.ProbeSummary = $"读取媒体信息超过 {ProbeTimeout.TotalSeconds:0} 秒，已放弃。";
            });
        }
        catch (Exception exception)
        {
            Post(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                file.ProbeFailed = true;
                file.StatusText = "探测失败";
                file.ProbeSummary = exception.Message;
                ShowInfoBar(
                    "无法读取媒体信息",
                    $"{file.FileName}：{exception.Message}",
                    InfoBarSeverity.Warning);
            });
        }
        finally
        {
            Post(() => FinishProbe(file));
        }
    }

    private void FinishProbe(VideoFileItem file)
    {
        if (probeCancellations.Remove(file, out var cancellation))
        {
            cancellation.Dispose();
        }

        var wasProbing = file.IsProbing;
        file.IsProbing = false;
        if (wasProbing && pendingProbes > 0)
        {
            pendingProbes--;
        }

        if (wasProbing)
        {
            UpdateStartState();
            if (pendingProbes == 0 || ReferenceEquals(file, SelectedFile ?? Files.FirstOrDefault()))
            {
                RefreshPreview();
            }
        }
    }

    /// <summary>Cancels an in-flight probe and stops counting it so Start can re-enable immediately.</summary>
    private void CancelProbe(VideoFileItem file)
    {
        if (probeCancellations.TryGetValue(file, out var cancellation))
        {
            cancellation.Cancel();
        }

        if (file.IsProbing)
        {
            file.IsProbing = false;
            if (pendingProbes > 0)
            {
                pendingProbes--;
            }
        }
    }

    private void UpdateStartState()
    {
        OnPropertyChanged(nameof(CanStartBatch));
        OnPropertyChanged(nameof(FileCountText));
        StartBatchCommand.NotifyCanExecuteChanged();
    }

    private void ApplyProbe(VideoFileItem file, MediaInfo info)
    {
        if (!file.IsProbing)
        {
            return;
        }

        file.Probe = info;
        if (VideoJobBuilder.SourceIsTenBit(info))
        {
            tenBitSources.Add(file);
        }

        var video = info.Streams?.FirstOrDefault(stream =>
            stream.Kind == MediaStreamKind.Video);
        var duration = info.Duration ?? video?.Duration;

        file.DurationText = FormatDuration(duration);
        file.ResolutionText = video is { Width: { } width, Height: { } height } ? $"{width}×{height}" : "—";
        file.CodecText = FormatCodec(video);
        if (info.SizeBytes is { } size)
        {
            file.SizeText = VideoFileItem.FormatSize(size);
        }

        file.ProbeSummary = BuildProbeSummary(info, video, duration);
        if (file.StatusText == "探测中…")
        {
            file.StatusText = "待处理";
        }

        if (ReferenceEquals(SelectedFile, file))
        {
            OnPropertyChanged(nameof(SelectedFile));
        }
    }

    private void OnFilesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!batchUpdating)
        {
            UpdateStartState();
            RefreshMirror();
        }
    }

    private void OnJobProgressChanged(object? sender, JobProgress progress)
    {
        if (dispatcher.HasThreadAccess)
        {
            ApplyProgress(progress);
            return;
        }

        dispatcher.TryEnqueue(() => ApplyProgress(progress));
    }

    private void ApplyProgress(JobProgress progress)
    {
        if (progress.State is JobState.Completed or JobState.Failed or JobState.Cancelled or JobState.Skipped)
        {
            ReleaseReservation(progress.JobId);
        }

        var file = Items.FirstOrDefault(candidate => candidate.JobId == progress.JobId);
        if (file is null)
        {
            return;
        }

        file.Percent = double.IsFinite(progress.Percent) ? Math.Clamp(progress.Percent, 0, 100) : 0;
        var wasRunning = file.IsRunning;
        file.IsRunning = progress.State is JobState.Pending
            or JobState.Probing
            or JobState.Queued
            or JobState.Running;

        if (file.IsRunning != wasRunning)
        {
            UpdateStartState();
        }

        switch (progress.State)
        {
            case JobState.Pending:
                file.StatusText = "等待中";
                break;
            case JobState.Probing:
                file.StatusText = "探测中";
                break;
            case JobState.Queued:
                file.StatusText = "排队中";
                break;
            case JobState.Running:
                file.StatusText = progress.Speed > 0 ? $"转码中 {progress.Speed:0.00}x" : "转码中";
                break;
            case JobState.Completed:
                file.StatusText = "完成";
                file.Percent = 100;
                break;
            case JobState.Failed:
                file.StatusText = "失败";
                ShowInfoBar(
                    "任务失败",
                    $"{file.FileName}：{progress.Message ?? "ffmpeg 返回错误"}",
                    InfoBarSeverity.Error);
                break;
            case JobState.Cancelled:
                file.StatusText = "已取消";
                break;
            case JobState.Skipped:
                file.StatusText = "已跳过";
                break;
        }
    }

    private bool IsJobActive(Guid? jobId) =>
        jobId is { } id
        && aggregator.GetJobProgress(id) is { } progress
        && progress.State is JobState.Pending
            or JobState.Probing
            or JobState.Queued
            or JobState.Running;

    private void ReleaseReservation(Guid jobId)
    {
        if (reservedByJob.Remove(jobId, out var reservedPath))
        {
            reservedOutputs.Remove(reservedPath);
        }
    }

    private void Post(Action action)
    {
        if (dispatcher.HasThreadAccess)
        {
            action();
        }
        else
        {
            dispatcher.TryEnqueue(() => action());
        }
    }

    private void ShowInfoBar(string title, string message, InfoBarSeverity infoBarSeverity)
    {
        const int maxLength = 600;
        InfoBarTitle = title;
        InfoBarMessage = message.Length <= maxLength ? message : message[..maxLength];
        Severity = infoBarSeverity;
        IsInfoBarOpen = true;
    }

    private static int? PositiveInt(double value, string label)
    {
        if (double.IsNaN(value))
        {
            return null;
        }

        if (value <= 0)
        {
            throw new VideoConfigurationException($"{label}必须大于 0；留空表示保持原始值。");
        }

        return (int)Math.Round(value);
    }

    private static int? OptionalInt(double value) =>
        double.IsNaN(value) ? null : (int)Math.Round(value);

    private static string? OptionalText(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int NonNegativeInt(double value, string label)
    {
        if (double.IsNaN(value))
        {
            return 0;
        }

        if (value < 0)
        {
            throw new VideoConfigurationException($"{label}不能为负数。");
        }

        return (int)Math.Round(value);
    }

    private static string FormatDuration(TimeSpan? duration) => duration is { } value
        ? $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}"
        : "—";

    private static string FormatCodec(MediaStreamInfo? video)
    {
        if (video is null)
        {
            return "—";
        }

        var parts = new List<string> { video.CodecName };
        if (!string.IsNullOrWhiteSpace(video.Profile))
        {
            parts.Add(video.Profile);
        }

        parts.Add($"{video.BitDepth ?? 8}bit");
        return string.Join(" · ", parts);
    }

    private static string BuildProbeSummary(MediaInfo info, MediaStreamInfo? video, TimeSpan? duration)
    {
        var lines = new List<string>
        {
            $"容器 {info.FormatName} · 时长 {FormatDuration(duration)} · 大小 {VideoFileItem.FormatSize(info.SizeBytes)}",
        };

        if (video is not null)
        {
            var resolution = video is { Width: { } width, Height: { } height } ? $"{width}×{height}" : "未知分辨率";
            var frameRate = video.FrameRate is { } fps ? $"{fps:0.###} fps" : "帧率未知";
            lines.Add($"{FormatCodec(video)} · {resolution} · {frameRate}");

            if (video.Color is { } color)
            {
                var colorParts = new[] { color.Space, color.Transfer, color.Primaries }
                    .Where(part => !string.IsNullOrWhiteSpace(part));
                var joined = string.Join(" / ", colorParts);
                if (joined.Length > 0)
                {
                    lines.Add($"色彩 {joined}");
                }
            }

            if (video.BitRate is { } videoBitRate)
            {
                lines.Add($"视频码率 {videoBitRate / 1_000_000d:0.0} Mb/s");
            }
        }

        return string.Join("\n", lines);
    }
}
