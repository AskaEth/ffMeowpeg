using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FfMeowpeg.App.Services;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Execution;
using FfMeowpeg.Core.Image;
using FfMeowpeg.Core.Jobs;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FfMeowpeg.App.ViewModels.Pages.Image;

public sealed partial class ImagePageViewModel : MediaPageViewModelBase, IDisposable
{
    private static readonly HashSet<string> RejectedInputExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".heic", ".heif" };

    private readonly IMediaProbe probe;
    private readonly IJobQueue queue;
    private readonly IOutputPlanner outputPlanner;
    private readonly IProgressAggregator aggregator;
    private readonly IProcessRunner processRunner;
    private readonly MediaToolchain toolchain;
    private readonly ISettingsService settings;
    private readonly DispatcherQueue dispatcher;
    private readonly ImageJobBuilder jobBuilder = new();
    private readonly ImageBatchPlanner batchPlanner;
    private readonly Dictionary<Guid, MediaFileRowViewModel> rowsByJob = [];
    private readonly Dictionary<string, MediaFileRowViewModel> rowsByPath = new(PathComparer);
    private readonly Dictionary<string, MediaInfo> probes = new(PathComparer);
    private readonly List<ImageStructureItem> structureCache = [];
    private readonly Dictionary<Guid, PendingPngStrip> pendingPngStrips = [];

    private bool initialized;
    private bool refreshing;
    private bool disposed;
    private bool structureAvailable;
    private bool syncingConflict;
    private bool normalizingFormat;
    private string? lastPalettePath;
    private string? layoutCacheKey;
    private string? lastLayoutError;
    private string? lastOutputWarning;
    private bool outputUsesSourceDirectory;
    private ImageSourceLayout? layoutCache;
    private string? structureCacheKey;
    private DispatcherQueueTimer? refreshTimer;
    private CancellationTokenSource batchCancellation = new();
    private readonly List<CancellationTokenSource> batchCancellations = [];

    public ImagePageViewModel(
        IMediaProbe probe,
        IJobQueue queue,
        IOutputPlanner outputPlanner,
        IProgressAggregator aggregator,
        IProcessRunner processRunner,
        MediaToolchain toolchain,
        ISettingsService settings,
        DispatcherQueue dispatcher)
        : base(
            settings,
            "图片",
            "格式转换、缩放、批量处理与动图。",
            "\uEB9F",
            "尚未导入图片",
            "拖入图片或文件夹，也可以添加视频来提取帧。",
            "选择图片")
    {
        this.probe = probe ?? throw new ArgumentNullException(nameof(probe));
        this.queue = queue ?? throw new ArgumentNullException(nameof(queue));
        this.outputPlanner = outputPlanner ?? throw new ArgumentNullException(nameof(outputPlanner));
        this.aggregator = aggregator ?? throw new ArgumentNullException(nameof(aggregator));
        this.processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        this.toolchain = toolchain ?? throw new ArgumentNullException(nameof(toolchain));
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        batchPlanner = new ImageBatchPlanner(outputPlanner);
        batchCancellations.Add(batchCancellation);
        refreshTimer = dispatcher.CreateTimer();
        refreshTimer.Interval = TimeSpan.FromMilliseconds(150);
        refreshTimer.IsRepeating = false;
        refreshTimer.Tick += OnRefreshTimerTick;
        settings.Changed += OnSettingsChanged;

        StartCommand = new AsyncRelayCommand(ExecuteStartAsync, CanStartNow);

        SelectedMode = Modes[0];
        SelectedFormat = Formats[0];
        SelectedChroma = ChromaOptions[0];
        SelectedFit = FitOptions[0];
        SelectedRotation = RotationOptions[0];
        SelectedExif = OrientationOptions[0];
        SelectedAnimatedFormat = AnimatedFormats[0];
        SelectedPaletteMode = PaletteOptions[0];
        SelectedSequenceFormat = SequenceFormats[0];
        SelectedConflict = ConflictOptions.FirstOrDefault(option => option.Value == settings.Current.ConflictPolicy)
            ?? ConflictOptions[2];

        aggregator.JobProgressChanged += OnJobProgressChanged;
        Files.CollectionChanged += OnFilesCollectionChanged;

        initialized = true;
        ApplyFormatDefaults(SelectedFormat);
        QuickPresets.Configure(
            () => (SelectedFormat, Quality, IsLossless, IsProgressive, SelectedChroma, Dpi, PreserveMetadata),
            state =>
            {
                SelectedFormat = state.SelectedFormat;
                Quality = state.Quality;
                IsLossless = state.IsLossless;
                IsProgressive = state.IsProgressive;
                SelectedChroma = state.SelectedChroma;
                Dpi = state.Dpi;
                PreserveMetadata = state.PreserveMetadata;
            },
            ("高清 JPEG", "质量 92", "常用照片格式，透明通道将丢失",
                () => SetEncoding(ImageFormat.Jpeg, 92)),
            ("轻量 JPEG", "质量 75", "压缩照片体积，透明通道将丢失",
                () => SetEncoding(ImageFormat.Jpeg, 75)),
            ("网页 WebP", "质量 80", "适合网页图片，支持透明背景",
                () => SetEncoding(ImageFormat.WebP, 80)),
            ("无损 PNG", "支持透明背景", "使用 PNG 无损编码，适合截图与图标",
                () => SetEncoding(ImageFormat.Png, 100)));

        RefreshDerivedState();
    }

    private void SetEncoding(ImageFormat format, int quality)
    {
        var preserve = PreserveMetadata;
        SelectedFormat = Formats.First(item => item.Format == format);
        Quality = quality;
        IsLossless = format == ImageFormat.Png;
        IsProgressive = false;
        SelectedChroma = ChromaOptions[0];
        PreserveMetadata = preserve && SelectedFormat.PreservesExif;
    }

    partial void OnSelectedModeChanged(ImageModeOption? value) =>
        QuickPresets.BarVisibility = value?.Value == ImagePageMode.Still ? Visibility.Visible : Visibility.Collapsed;

    partial void OnIsBusyChanged(bool value) => QuickPresets.IsEnabled = !value;

    public override IAsyncRelayCommand StartCommand { get; }

    public override IReadOnlySet<string> AcceptedExtensions { get; } =
        new HashSet<string>(
            MediaExtensions.Image.Concat(MediaExtensions.Video),
            StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ImageModeOption> Modes { get; } =
    [
        new(ImagePageMode.Still, "图片转换"),
        new(ImagePageMode.Animated, "动图（GIF/WebP/APNG）"),
        new(ImagePageMode.FrameSequence, "视频拆帧序列"),
        new(ImagePageMode.SequenceVideo, "帧序列合成视频"),
        new(ImagePageMode.Rename, "批量重命名"),
    ];

    public IReadOnlyList<ImageFormatInfo> Formats => ImageFormatCatalog.Available;

    public IReadOnlyList<ChromaOption> ChromaOptions { get; } =
    [
        new(ImageChromaSubsampling.Auto, "自动"),
        new(ImageChromaSubsampling.Yuv420, "4:2:0"),
        new(ImageChromaSubsampling.Yuv422, "4:2:2"),
        new(ImageChromaSubsampling.Yuv444, "4:4:4"),
    ];

    public IReadOnlyList<FitOption> FitOptions { get; } =
    [
        new(ImageFitMode.Fit, "适配（保持比例）"),
        new(ImageFitMode.Fill, "填充（裁切溢出）"),
        new(ImageFitMode.Stretch, "拉伸（忽略比例）"),
    ];

    public IReadOnlyList<RotationOption> RotationOptions { get; } =
    [
        new(0, "不旋转"),
        new(90, "顺时针 90°"),
        new(180, "旋转 180°"),
        new(270, "逆时针 90°"),
    ];

    public IReadOnlyList<OrientationOption> OrientationOptions { get; } =
    [
        new(ImageExifOrientation.Auto, "自动（按 EXIF 旋转）"),
        new(ImageExifOrientation.Ignore, "忽略（保留原始像素）"),
        new(ImageExifOrientation.Normal, "强制 1（正常）"),
        new(ImageExifOrientation.FlipHorizontal, "强制 2（水平翻转）"),
        new(ImageExifOrientation.Rotate180, "强制 3（旋转 180°）"),
        new(ImageExifOrientation.FlipVertical, "强制 4（垂直翻转）"),
        new(ImageExifOrientation.Transpose, "强制 5（转置）"),
        new(ImageExifOrientation.Rotate90Clockwise, "强制 6（顺时针 90°）"),
        new(ImageExifOrientation.Transverse, "强制 7（反转置）"),
        new(ImageExifOrientation.Rotate90CounterClockwise, "强制 8（逆时针 90°）"),
    ];

    public IReadOnlyList<ConflictOption> ConflictOptions { get; } =
    [
        new(OutputConflictPolicy.Fail, "已存在则失败"),
        new(OutputConflictPolicy.Overwrite, "覆盖"),
        new(OutputConflictPolicy.Rename, "自动改名"),
        new(OutputConflictPolicy.Skip, "跳过"),
    ];

    public IReadOnlyList<AnimatedFormatOption> AnimatedFormats { get; } =
    [
        new(ImageAnimatedFormat.Gif, "GIF"),
        new(ImageAnimatedFormat.WebP, "WebP"),
        new(ImageAnimatedFormat.Apng, "APNG"),
    ];

    public IReadOnlyList<PaletteOption> PaletteOptions { get; } =
    [
        new(ImagePaletteMode.GeneratePerJob, "每条任务内生成"),
        new(ImagePaletteMode.Reuse, "复用调色板（批量先生成一次）"),
    ];

    public IReadOnlyList<SequenceFormatOption> SequenceFormats { get; } =
    [
        new(ImageSequenceVideoFormat.Mp4, "MP4（H.264）"),
        new(ImageSequenceVideoFormat.Gif, "GIF"),
        new(ImageSequenceVideoFormat.WebP, "WebP"),
        new(ImageSequenceVideoFormat.Apng, "APNG"),
    ];

    public ObservableCollection<ImageStructureItem> ImportedStructure { get; } = [];

    [ObservableProperty]
    private ImageModeOption? selectedMode;

    [ObservableProperty]
    private ImageFormatInfo? selectedFormat;

    [ObservableProperty]
    private double quality = 90;

    [ObservableProperty]
    private bool isLossless;

    [ObservableProperty]
    private bool isProgressive;

    [ObservableProperty]
    private ChromaOption? selectedChroma;

    [ObservableProperty]
    private FitOption? selectedFit;

    [ObservableProperty]
    private double resizeWidth;

    [ObservableProperty]
    private double resizeHeight;

    [ObservableProperty]
    private double resizePercent;

    [ObservableProperty]
    private bool noUpscale;

    [ObservableProperty]
    private double cropX;

    [ObservableProperty]
    private double cropY;

    [ObservableProperty]
    private double cropWidth;

    [ObservableProperty]
    private double cropHeight;

    [ObservableProperty]
    private RotationOption? selectedRotation;

    [ObservableProperty]
    private OrientationOption? selectedExif;

    [ObservableProperty]
    private double dpi;

    [ObservableProperty]
    private bool preserveMetadata;

    [ObservableProperty]
    private string outputTemplate = "{name}";

    [ObservableProperty]
    private string sequenceInputPattern = string.Empty;

    [ObservableProperty]
    private string sequenceOutputName = "sequence";

    [ObservableProperty]
    private string framePattern = "{name}_%05d.png";

    [ObservableProperty]
    private double frameStartNumber = 1;

    [ObservableProperty]
    private ConflictOption? selectedConflict;

    [ObservableProperty]
    private AnimatedFormatOption? selectedAnimatedFormat;

    [ObservableProperty]
    private PaletteOption? selectedPaletteMode;

    [ObservableProperty]
    private SequenceFormatOption? selectedSequenceFormat;

    [ObservableProperty]
    private double frameRate = 15;

    [ObservableProperty]
    private double loopCount;

    [ObservableProperty]
    private double paletteColors = 256;

    [ObservableProperty]
    private double sequenceCrf = 20;

    [ObservableProperty]
    private double stillImageDuration = 3;

    [ObservableProperty]
    private bool preserveStructure;

    [ObservableProperty]
    private bool preserveStructureAvailable;

    [ObservableProperty]
    private string mirrorNote = "导入文件后计算目录结构。";

    [ObservableProperty]
    private string structureSummary = "尚未导入文件。";

    [ObservableProperty]
    private string commandPreview = "导入文件后显示命令预览。";

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private string panelMessage = string.Empty;

    [ObservableProperty]
    private string panelMessageTitle = string.Empty;

    [ObservableProperty]
    private bool isPanelMessageOpen;

    [ObservableProperty]
    private InfoBarSeverity panelMessageSeverity = InfoBarSeverity.Informational;

    private ImagePageMode Mode => SelectedMode?.Value ?? ImagePageMode.Still;

    public bool PreserveStructureEnabled => PreserveStructureAvailable;

    public bool LosslessEnabled => SelectedFormat?.SupportsLossless == true;

    public bool ProgressiveEnabled => SelectedFormat?.SupportsProgressive == true;

    public bool ChromaEnabled => SelectedFormat?.SupportsChromaSubsampling == true;

    public bool DpiEnabled => SelectedFormat?.SupportsDpi == true;

    public bool AnimatedLosslessEnabled =>
        (Mode == ImagePageMode.Animated && SelectedAnimatedFormat?.Value == ImageAnimatedFormat.WebP)
        || (Mode == ImagePageMode.SequenceVideo && SelectedSequenceFormat?.Value == ImageSequenceVideoFormat.WebP);

    public bool PaletteEnabled =>
        (Mode == ImagePageMode.Animated && SelectedAnimatedFormat?.Value == ImageAnimatedFormat.Gif)
        || (Mode == ImagePageMode.SequenceVideo && SelectedSequenceFormat?.Value == ImageSequenceVideoFormat.Gif);

    public bool QualityEnabled => SelectedFormat?.SupportsQuality == true;

    public bool MetadataToggleEnabled => Mode switch
    {
        ImagePageMode.Still or ImagePageMode.FrameSequence => SelectedFormat?.PreservesExif == true,
        ImagePageMode.Animated => SelectedAnimatedFormat?.Value == ImageAnimatedFormat.Apng,
        ImagePageMode.SequenceVideo =>
            SelectedSequenceFormat?.Value is ImageSequenceVideoFormat.Apng or ImageSequenceVideoFormat.Mp4,
        _ => false,
    };

    public string MetadataNote => Mode switch
    {
        ImagePageMode.Animated => SelectedAnimatedFormat?.Value switch
        {
            ImageAnimatedFormat.Apng => "APNG 关闭开关时在合成后剥离 eXIf；GIF/WebP 不写 EXIF。",
            _ => "GIF/WebP 输出不写入 EXIF/GPS，保留/清除无差别。",
        },
        ImagePageMode.SequenceVideo => SelectedSequenceFormat?.Value switch
        {
            ImageSequenceVideoFormat.Apng => "APNG 关闭开关时在合成后剥离 eXIf。",
            ImageSequenceVideoFormat.Mp4 => "MP4 由 -map_metadata 控制容器标签。",
            _ => "GIF/WebP 输出不写入 EXIF/GPS，保留/清除无差别。",
        },
        ImagePageMode.Rename => "重命名模式只改文件名，不改变元数据。",
        _ => SelectedFormat switch
        {
            null => "—",
            { Format: ImageFormat.Png } => "PNG 会保留源 EXIF/GPS；关闭开关时任务完成后删除 eXIf 与文本块。",
            { Format: ImageFormat.Jxl } =>
                "JPEG XL 会写入 EXIF，ffmpeg 无法移除；该格式只能保留元数据，强制/忽略方向不可用。",
            { PreservesExif: true } => "该格式会保留 EXIF。",
            _ => "该格式输出不写入 EXIF/GPS；保留开关无效，清除始终满足。",
        },
    };

    public string FormatNote => SelectedFormat is { } format
        ? (format.Note ?? $"{format.DisplayName} · {format.Extension}")
        : "未选择输出格式。";

    public string ModeDescription => Mode switch
    {
        ImagePageMode.Animated => "把视频转成 GIF/WebP/APNG，或把静态图按时长循环转成动图；调色板可每条任务内生成或批量前生成一次复用。",
        ImagePageMode.FrameSequence => "把视频拆成编号帧序列。拆帧会写多个文件，直接运行 ffmpeg，不进入任务队列。",
        ImagePageMode.SequenceVideo => "把编号帧序列合成为 MP4/GIF/WebP/APNG 单个文件后入队。",
        ImagePageMode.Rename => "只改名不转码：按模板和冲突策略移动已导入的文件。",
        _ => "转换为 jpg/png/webp/avif/tiff/bmp/gif/jxl，支持缩放、裁剪、旋转、EXIF 方向、元数据开关。",
    };

    public string PaletteNote => SelectedPaletteMode?.Value == ImagePaletteMode.Reuse
        ? "批量开始前先按第一个输入生成一次调色板，后续动图复用它。"
        : "每条动图任务在同一个 ffmpeg 运行里生成并使用调色板。";

    public Visibility StillVisibility => VisibleWhen(Mode == ImagePageMode.Still);

    public Visibility AnimatedVisibility => VisibleWhen(Mode == ImagePageMode.Animated);

    public Visibility FrameSequenceVisibility => VisibleWhen(Mode == ImagePageMode.FrameSequence);

    public Visibility SequenceVideoVisibility => VisibleWhen(Mode == ImagePageMode.SequenceVideo);

    public Visibility RenameVisibility => VisibleWhen(Mode == ImagePageMode.Rename);

    public Visibility FormatSectionVisibility =>
        VisibleWhen(Mode is ImagePageMode.Still or ImagePageMode.FrameSequence);

    public Visibility SizeSectionVisibility =>
        VisibleWhen(Mode is ImagePageMode.Still or ImagePageMode.FrameSequence);

    public Visibility AnimatedSectionVisibility =>
        VisibleWhen(Mode is ImagePageMode.Animated or ImagePageMode.SequenceVideo);

    public Visibility SequenceSectionVisibility =>
        VisibleWhen(Mode is ImagePageMode.Animated or ImagePageMode.FrameSequence or ImagePageMode.SequenceVideo);

    public Visibility TemplateVisibility =>
        VisibleWhen(Mode is ImagePageMode.Still or ImagePageMode.Animated or ImagePageMode.Rename);

    public Visibility StillOnlyVisibility => VisibleWhen(Mode == ImagePageMode.Still);

    public Visibility SequenceOutputVisibility => VisibleWhen(Mode == ImagePageMode.SequenceVideo);

    public Visibility PreviewVisibility => VisibleWhen(Mode != ImagePageMode.SequenceVideo || !string.IsNullOrWhiteSpace(SequenceInputPattern));

    public Visibility StillDurationVisibility => VisibleWhen(Mode == ImagePageMode.Animated);

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        aggregator.JobProgressChanged -= OnJobProgressChanged;
        Files.CollectionChanged -= OnFilesCollectionChanged;
        settings.Changed -= OnSettingsChanged;
        refreshTimer?.Stop();
        foreach (var cancellation in batchCancellations)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
    }

    partial void OnSelectedFormatChanged(ImageFormatInfo? value)
    {
        if (!initialized || normalizingFormat)
        {
            return;
        }

        ApplyFormatDefaults(value);
        ScheduleRefresh();
    }

    partial void OnSelectedConflictChanged(ConflictOption? value)
    {
        if (!initialized || syncingConflict || value is null)
        {
            return;
        }

        if (settings.Current.ConflictPolicy == value.Value)
        {
            return;
        }

        var previous = settings.Current.ConflictPolicy;
        settings.Current.ConflictPolicy = value.Value;
        try
        {
            settings.Save();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            settings.Current.ConflictPolicy = previous;
            syncingConflict = true;
            try
            {
                SelectedConflict = ConflictOptions.FirstOrDefault(option => option.Value == previous) ?? value;
            }
            finally
            {
                syncingConflict = false;
            }

            ShowMessage("无法保存冲突策略", exception.Message, InfoBarSeverity.Error);
        }
    }

    partial void OnPreserveMetadataChanged(bool value)
    {
        if (!initialized || normalizingFormat || value)
        {
            return;
        }

        if (Mode is ImagePageMode.Still or ImagePageMode.FrameSequence
            && SelectedFormat?.CanStripExif == false)
        {
            normalizingFormat = true;
            try
            {
                PreserveMetadata = true;
            }
            finally
            {
                normalizingFormat = false;
            }

            ShowMessage(
                "无法清除元数据",
                $"{SelectedFormat!.DisplayName} 会写入 EXIF，但 ffmpeg 无法移除；该格式只能保留。",
                InfoBarSeverity.Warning);
        }
    }

    private void ApplyFormatDefaults(ImageFormatInfo? format)
    {
        if (format is null)
        {
            return;
        }

        normalizingFormat = true;
        try
        {
            if (!format.SupportsDpi)
            {
                Dpi = 0;
            }

            if (!format.SupportsLossless)
            {
                IsLossless = false;
            }

            if (!format.SupportsProgressive)
            {
                IsProgressive = false;
            }

            if (!format.SupportsChromaSubsampling)
            {
                SelectedChroma = ChromaOptions[0];
            }
            else if (format.Format == ImageFormat.WebP
                && SelectedChroma?.Value is not (ImageChromaSubsampling.Auto or ImageChromaSubsampling.Yuv420))
            {
                SelectedChroma = ChromaOptions[0];
            }

            PreserveMetadata = format.PreservesExif;
        }
        finally
        {
            normalizingFormat = false;
        }
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (disposed)
        {
            return;
        }

        InvalidateLayoutCache();
        ScheduleRefresh();

        var policy = settings.Current.ConflictPolicy;
        if (SelectedConflict?.Value == policy)
        {
            return;
        }

        syncingConflict = true;
        try
        {
            SelectedConflict = ConflictOptions.FirstOrDefault(option => option.Value == policy) ?? SelectedConflict;
        }
        finally
        {
            syncingConflict = false;
        }
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!initialized || refreshing)
        {
            return;
        }

        QuickPresets.RefreshSelection();
        if (e.PropertyName is nameof(CommandPreview) or nameof(StructureSummary) or nameof(MirrorNote)
            or nameof(PreserveStructureAvailable) or nameof(PanelMessage) or nameof(PanelMessageTitle)
            or nameof(PanelMessageSeverity) or nameof(IsPanelMessageOpen) or nameof(IsBusy)
            or nameof(StatusMessage) or nameof(MetadataNote) or nameof(MetadataToggleEnabled))
        {
            return;
        }

        ScheduleRefresh();
    }

    private void OnRefreshTimerTick(DispatcherQueueTimer sender, object args) => RefreshDerivedState();

    private void ScheduleRefresh()
    {
        if (refreshing || !initialized || disposed)
        {
            return;
        }

        if (refreshTimer is null)
        {
            RefreshDerivedState();
            return;
        }

        refreshTimer.Stop();
        refreshTimer.Start();
    }

    private void RefreshDerivedState()
    {
        if (refreshing || !initialized || disposed)
        {
            return;
        }

        refreshing = true;
        try
        {
            UpdateStructure();
            UpdatePreview();
            RaiseComputedFlags();
            StartCommand.NotifyCanExecuteChanged();
        }
        finally
        {
            refreshing = false;
        }
    }

    private string ResolveOutputBaseDirectory()
    {
        var sourcePath = Mode == ImagePageMode.SequenceVideo && !string.IsNullOrWhiteSpace(SequenceInputPattern)
            ? SequenceInputPattern
            : Files.FirstOrDefault()?.FullPath;

        var resolution = ResolveOutputDirectory(sourcePath);
        outputUsesSourceDirectory = IsSourceDirectoryResolution(resolution);
        NoteOutputDirectoryWarning(resolution.Warning);
        return resolution.Directory;
    }

    private string ResolveFileOutputDirectory(string sourcePath)
    {
        var resolution = ResolveOutputDirectory(sourcePath);
        NoteOutputDirectoryWarning(resolution.Warning);
        return resolution.Directory;
    }

    private static bool IsSourceDirectoryResolution(OutputDirectoryResolution resolution) =>
        resolution.Source is OutputDirectorySource.SourceDirectory
            or OutputDirectorySource.FallbackSourceDirectory;

    private void NoteOutputDirectoryWarning(string? warning)
    {
        if (string.Equals(warning, lastOutputWarning, StringComparison.Ordinal))
        {
            return;
        }

        lastOutputWarning = warning;
        if (warning is not null)
        {
            ShowMessage("输出目录已回退", warning, InfoBarSeverity.Warning);
        }
    }

    private ImageSourceLayout GetLayout()
    {
        var outputDirectory = ResolveOutputBaseDirectory();
        var key = string.Join('\u0001', Files.Select(file => file.FullPath)) + '\u0002' + outputDirectory;
        if (layoutCache is not null && string.Equals(layoutCacheKey, key, StringComparison.Ordinal))
        {
            return layoutCache;
        }

        if (!ImageSourceLayoutResolver.TryAnalyze(
                Files.Select(file => file.FullPath),
                outputDirectory,
                out var layout,
                out var error))
        {
            if (!string.Equals(error, lastLayoutError, StringComparison.Ordinal))
            {
                lastLayoutError = error;
                ShowMessage("输出目录无效", error ?? "无法计算目录结构。", InfoBarSeverity.Error);
            }
        }
        else
        {
            lastLayoutError = null;
        }

        layoutCache = layout;
        layoutCacheKey = key;
        return layout;
    }

    private void InvalidateLayoutCache()
    {
        layoutCache = null;
        layoutCacheKey = null;
        structureCacheKey = null;
    }

    private void UpdateStructure()
    {
        var paths = Files.Select(file => file.FullPath).ToList();
        if (paths.Count == 0)
        {
            structureAvailable = false;
            PreserveStructureAvailable = false;
            MirrorNote = "导入文件后计算目录结构。";
            StructureSummary = "尚未导入文件。";
            PreserveStructure = false;
            UpdateImportedStructure(null, null);
            return;
        }

        var outputDirectory = ResolveOutputBaseDirectory();
        var layout = GetLayout();
        var available = layout.CanMirror && layout.HasNestedSources;
        PreserveStructureAvailable = available;
        if (!available)
        {
            structureAvailable = false;
            PreserveStructure = false;
        }
        else if (!structureAvailable)
        {
            structureAvailable = true;
            PreserveStructure = true;
        }

        MirrorNote = outputUsesSourceDirectory && !layout.CanMirror
            ? "使用源文件目录：每个文件输出到各自所在文件夹。"
            : layout.CanMirror && layout.MirrorRoot is { } root
                ? (layout.HasNestedSources
                    ? $"镜像根：{root} · 保留子文件夹结构"
                    : $"镜像根：{root} · {layout.DisabledReasonText}")
                : layout.DisabledReasonText;
        StructureSummary = outputUsesSourceDirectory && !available
            ? $"使用源文件目录 · {paths.Count} 个文件 · 按各自文件夹输出"
            : available
                ? $"镜像根 {layout.MirrorRoot} · {paths.Count} 个文件 · 保留子文件夹"
                : $"{layout.DisabledReasonText} · {paths.Count} 个文件";
        UpdateImportedStructure(layout, outputDirectory);
    }

    private void UpdateImportedStructure(ImageSourceLayout? layout, string? outputDirectory)
    {
        var key = layout is null || outputDirectory is null
            ? "none"
            : string.Join('\u0001', layout.Entries.Select(entry => entry.InputPath))
              + '\u0002' + outputDirectory
              + '\u0002' + UseGlobalOutputPath
              + '\u0002' + SettingsService.Current.OutputDirectory
              + '\u0002' + OutputDirectory
              + '\u0002' + OutputTemplate
              + '\u0002' + FramePattern
              + '\u0002' + PreserveStructure
              + '\u0002' + Mode
              + '\u0002' + ExtensionForCurrentMode();
        if (string.Equals(key, structureCacheKey, StringComparison.Ordinal))
        {
            return;
        }

        structureCacheKey = key;
        structureCache.Clear();
        if (layout is not null && outputDirectory is not null)
        {
            var keepStructure = PreserveStructure && layout.CanMirror && layout.HasNestedSources;
            foreach (var entry in layout.Entries)
            {
                var relative = string.IsNullOrEmpty(entry.RelativeDirectory)
                    ? Path.GetFileName(entry.InputPath)
                    : Path.Combine(entry.RelativeDirectory, Path.GetFileName(entry.InputPath));
                var destinationDirectory = outputUsesSourceDirectory
                    ? ResolveFileOutputDirectory(entry.InputPath)
                    : keepStructure && entry.RelativeDirectory.Length > 0
                        ? Path.Combine(outputDirectory, entry.RelativeDirectory)
                        : outputDirectory;
                var outputName = Mode == ImagePageMode.FrameSequence
                    ? RenderTemplate(FramePattern, entry.InputPath)
                    : RenderTemplate(OutputTemplate, entry.InputPath) + ExtensionForCurrentMode();
                var output = Path.Combine(destinationDirectory, outputName);
                structureCache.Add(new ImageStructureItem(Path.GetFileName(entry.InputPath), relative, output));
            }
        }

        ImportedStructure.Clear();
        foreach (var item in structureCache)
        {
            ImportedStructure.Add(item);
        }
    }

    private void UpdatePreview()
    {
        try
        {
            var preview = BuildPreview();
            if (lastOutputWarning is { } warning)
            {
                preview += "\n# " + warning;
            }

            CommandPreview = preview;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or FormatException
            or InvalidOperationException or IOException)
        {
            CommandPreview = $"参数无效：{exception.Message}";
        }
    }

    private string BuildPreview()
    {
        if (Mode == ImagePageMode.SequenceVideo)
        {
            if (string.IsNullOrWhiteSpace(SequenceInputPattern))
            {
                return "填写帧序列通配符（例如 C:\frames\f_%05d.png）后显示命令预览。";
            }

            var output = Path.Combine(
                ResolveOutputBaseDirectory(),
                SanitizeName(SequenceOutputName) + ExtensionForSequenceVideo());
            var sequencePalette = lastPalettePath
                ?? (SelectedPaletteMode?.Value == ImagePaletteMode.Reuse ? "palette.png" : null);
            var plan = jobBuilder.BuildSequenceVideo(
                SequenceInputPattern,
                output,
                BuildSequenceVideoSettings(sequencePalette));
            return "ffmpeg " + plan.CommandPreview;
        }

        if (Files.Count == 0)
        {
            return "导入文件后显示命令预览。";
        }

        var layout = GetLayout();
        if (!PreserveStructure)
        {
            layout = layout with { CanMirror = false };
        }

        var input = Files[0].FullPath;
        if (IsRejectedInput(input, out var rejection))
        {
            return $"不支持：{rejection}";
        }

        switch (Mode)
        {
            case ImagePageMode.Animated:
                {
                    var output = PreviewOutputPath(layout, input, RenderTemplate(OutputTemplate, input) + ExtensionForAnimated());
                    var palettePath = lastPalettePath
                        ?? (SelectedPaletteMode?.Value == ImagePaletteMode.Reuse ? "palette.png" : null);
                    var plan = jobBuilder.BuildAnimated(input, output, BuildAnimationSettings(palettePath, input));
                    return "ffmpeg " + plan.CommandPreview;
                }

            case ImagePageMode.FrameSequence:
                {
                    var output = PreviewOutputPath(layout, input, RenderTemplate(FramePattern, input));
                    var previewSettings = BuildFrameSequenceSettings() with
                    {
                        StillImageDurationSeconds = IsStillInput(input) ? ClampStillDuration() : null,
                    };
                    var plan = jobBuilder.BuildFrameSequence(input, output, previewSettings);
                    return "ffmpeg " + plan.CommandPreview + "（拆帧直接运行，不入队）";
                }

            case ImagePageMode.Rename:
                {
                    var output = PreviewOutputPath(layout, input, RenderTemplate(OutputTemplate, input) + Path.GetExtension(input));
                    return $"重命名：{input}\n     → {output}";
                }

            default:
                {
                    var output = PreviewOutputPath(layout, input, RenderTemplate(OutputTemplate, input) + ExtensionForStill());
                    var plan = jobBuilder.BuildStillImage(input, output, BuildImageSettings());
                    return "ffmpeg " + plan.CommandPreview;
                }
        }
    }

    private string PreviewOutputPath(ImageSourceLayout layout, string inputPath, string fileName) =>
        layout.BuildOutputPath(ResolveOutputBaseDirectory(), inputPath, fileName);

    private void RaiseComputedFlags()
    {
        OnPropertyChanged(nameof(PreserveStructureEnabled));
        OnPropertyChanged(nameof(LosslessEnabled));
        OnPropertyChanged(nameof(ProgressiveEnabled));
        OnPropertyChanged(nameof(ChromaEnabled));
        OnPropertyChanged(nameof(DpiEnabled));
        OnPropertyChanged(nameof(AnimatedLosslessEnabled));
        OnPropertyChanged(nameof(PaletteEnabled));
        OnPropertyChanged(nameof(QualityEnabled));
        OnPropertyChanged(nameof(MetadataToggleEnabled));
        OnPropertyChanged(nameof(MetadataNote));
        OnPropertyChanged(nameof(StillDurationVisibility));
        OnPropertyChanged(nameof(FormatNote));
        OnPropertyChanged(nameof(ModeDescription));
        OnPropertyChanged(nameof(PaletteNote));
        OnPropertyChanged(nameof(StillVisibility));
        OnPropertyChanged(nameof(AnimatedVisibility));
        OnPropertyChanged(nameof(FrameSequenceVisibility));
        OnPropertyChanged(nameof(SequenceVideoVisibility));
        OnPropertyChanged(nameof(RenameVisibility));
        OnPropertyChanged(nameof(FormatSectionVisibility));
        OnPropertyChanged(nameof(SizeSectionVisibility));
        OnPropertyChanged(nameof(AnimatedSectionVisibility));
        OnPropertyChanged(nameof(SequenceSectionVisibility));
        OnPropertyChanged(nameof(TemplateVisibility));
        OnPropertyChanged(nameof(StillOnlyVisibility));
        OnPropertyChanged(nameof(SequenceOutputVisibility));
        OnPropertyChanged(nameof(PreviewVisibility));
    }

    private void OnFilesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (var row in e.OldItems.OfType<MediaFileRowViewModel>())
            {
                rowsByPath.Remove(row.FullPath);
                probes.Remove(row.FullPath);
            }
        }

        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            rowsByJob.Clear();
            rowsByPath.Clear();
            probes.Clear();
            batchCancellation.Cancel();
            InvalidateLayoutCache();
        }

        if (e.NewItems is not null)
        {
            foreach (var item in e.NewItems.OfType<MediaFileRowViewModel>())
            {
                rowsByPath[item.FullPath] = item;
                _ = ProbeAsync(item);
            }
        }

        InvalidateLayoutCache();
        ScheduleRefresh();
    }

    private Task ProbeAsync(MediaFileRowViewModel row) =>
        ProbeRowAsync(row, probe, ApplyProbe, exception =>
        {
            row.CodecText = "无法读取";
            row.DurationText = "—";
            if (!IsRejectedInput(row.FullPath, out var rejection))
            {
                ShowMessage("读取失败", $"{row.FileName}：{exception.Message}", InfoBarSeverity.Warning);
            }
            else
            {
                row.StatusText = rejection;
            }
        });

    private void ApplyProbe(MediaFileRowViewModel row, MediaInfo info)
    {
        probes[row.FullPath] = info;
        var stream = info.Streams?.FirstOrDefault(item => item.Kind == MediaStreamKind.Video)
            ?? info.Streams?.FirstOrDefault(item => item.Kind == MediaStreamKind.Image);
        var label = ImageFormatCatalog.DescribeCodec(stream?.CodecName, info.FormatName);
        var dimensions = stream?.Width is { } width && stream.Height is { } height
            ? $"{width}×{height}"
            : null;
        row.CodecText = dimensions is null ? label : $"{label} · {dimensions}";
        row.DurationText = ImageInputClassifier.IsStillImage(info) ? "图片" : FormatDuration(info.Duration);
        ScheduleRefresh();
    }

    private bool CanStartNow() =>
        !IsBusy && (Files.Count > 0 || (Mode == ImagePageMode.SequenceVideo && !string.IsNullOrWhiteSpace(SequenceInputPattern)));

    private async Task ExecuteStartAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        ClosePanelMessage();
        ResetRows();
        batchCancellation = new CancellationTokenSource();
        batchCancellations.Add(batchCancellation);
        StartCommand.NotifyCanExecuteChanged();

        try
        {
            if (ResolveOutputDirectory(Files.FirstOrDefault()?.FullPath ?? SequenceInputPattern).Warning is { } warning)
            {
                ShowMessage("输出目录已回退", warning, InfoBarSeverity.Warning);
            }

            switch (Mode)
            {
                case ImagePageMode.Animated:
                    await StartStillOrAnimatedAsync(animated: true);
                    break;
                case ImagePageMode.FrameSequence:
                    await StartFrameSequenceAsync();
                    break;
                case ImagePageMode.SequenceVideo:
                    await StartSequenceVideoAsync();
                    break;
                case ImagePageMode.Rename:
                    await StartRenameAsync();
                    break;
                default:
                    await StartStillOrAnimatedAsync(animated: false);
                    break;
            }
        }
        catch (Exception exception)
        {
            ShowMessage("任务失败", exception.Message, InfoBarSeverity.Error);
        }
        finally
        {
            IsBusy = false;
            StartCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task StartStillOrAnimatedAsync(bool animated)
    {
        var paths = Files.Select(file => file.FullPath).ToList();
        if (paths.Count == 0)
        {
            ShowMessage("没有输入文件", "请先导入文件。", InfoBarSeverity.Warning);
            return;
        }

        var token = batchCancellation.Token;
        ImageSettings? stillSettings = null;
        AnimationSettings? animationSettings = null;
        string? palettePath = null;
        if (animated)
        {
            animationSettings = BuildAnimationSettings(null);
            if (animationSettings.Format == ImageAnimatedFormat.Gif
                && animationSettings.PaletteMode == ImagePaletteMode.Reuse)
            {
                var paletteSource = paths.FirstOrDefault(path => !IsRejectedInput(path, out _));
                if (paletteSource is null)
                {
                    ShowMessage("没有可用输入", "所有输入都是 HEIC/HEIF，无法生成调色板。", InfoBarSeverity.Warning);
                    return;
                }

                palettePath = await GeneratePaletteAsync(
                    paletteSource,
                    BuildAnimationSettings(null, paletteSource),
                    token);
                if (palettePath is null)
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    ShowMessage(
                        "调色板生成失败",
                        "已改为每条任务内生成调色板，继续入队。",
                        InfoBarSeverity.Warning);
                    animationSettings = animationSettings with
                    {
                        PaletteMode = ImagePaletteMode.GeneratePerJob,
                        PalettePath = null,
                    };
                }
                else
                {
                    lastPalettePath = palettePath;
                    animationSettings = animationSettings with { PalettePath = palettePath };
                }
            }
        }
        else
        {
            stillSettings = BuildImageSettings();
        }

        var extension = animated ? ExtensionForAnimated() : ExtensionForStill();
        var policy = SelectedConflict?.Value ?? OutputConflictPolicy.Rename;
        var batchItems = new List<ImageBatchItem>(paths.Count);
        try
        {
            var outputDirectory = ResolveOutputBaseDirectory();
            if (outputUsesSourceDirectory)
            {
                // Source-directory mode is per file: group by each file's own folder so a batch that
                // spans A\sub1 and A\sub2 stays split instead of collapsing into the first folder.
                foreach (var group in paths.GroupBy(ResolveFileOutputDirectory, PathComparer))
                {
                    batchItems.AddRange(batchPlanner.Plan(new ImageBatchRequest(
                        group.ToList(),
                        group.Key,
                        OutputTemplate,
                        extension,
                        policy,
                        PreserveStructure: false)).Items);
                }
            }
            else
            {
                batchItems.AddRange(batchPlanner.Plan(new ImageBatchRequest(
                    paths,
                    outputDirectory,
                    OutputTemplate,
                    extension,
                    policy,
                    PreserveStructure)).Items);
            }
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or FormatException)
        {
            if (palettePath is not null)
            {
                TryDeleteFile(palettePath);
                lastPalettePath = null;
            }

            ShowMessage("无法规划输出", exception.Message, InfoBarSeverity.Error);
            return;
        }

        var enqueued = 0;
        var enqueueFailed = false;
        var animationJobIds = new List<Guid>();
        foreach (var item in batchItems)
        {
            var row = FindRow(item.InputPath);
            if (row is null)
            {
                continue;
            }

            if (IsRejectedInput(item.InputPath, out var rejection))
            {
                row.StatusText = "不支持";
                ShowMessage("不支持的输入", rejection, InfoBarSeverity.Warning);
                continue;
            }

            if (item.Action == OutputPlanAction.Skip)
            {
                row.StatusText = "已存在，跳过";
                row.Percent = 100;
                continue;
            }

            ImageJobPlan plan;
            try
            {
                if (animated)
                {
                    var jobSettings = animationSettings! with
                    {
                        StillImageDurationSeconds = IsStillInput(item.InputPath) ? ClampStillDuration() : null,
                    };
                    plan = jobBuilder.BuildAnimated(item.InputPath, item.OutputPath, jobSettings);
                }
                else
                {
                    plan = jobBuilder.BuildStillImage(item.InputPath, item.OutputPath, stillSettings!);
                }
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                row.StatusText = "参数错误";
                ShowMessage("无法创建任务", $"{row.FileName}：{exception.Message}", InfoBarSeverity.Error);
                continue;
            }

            var pendingStrip = plan.PngMetadataStrip is { } stripMode
                ? new PendingPngStrip(item.OutputPath, stripMode)
                : null;
            if (!TryEnqueue(plan, row, "排队", out var jobId, pendingStrip))
            {
                enqueueFailed = true;
                break;
            }

            if (animated)
            {
                animationJobIds.Add(jobId);
            }

            enqueued++;
        }

        if (palettePath is not null)
        {
            lastPalettePath = null;
            _ = CleanupPaletteAsync(palettePath, animationJobIds, CancellationToken.None);
        }

        if (enqueueFailed)
        {
            return;
        }

        StatusMessage = $"已入队 {enqueued} 个图片任务。";
        if (enqueued == 0 && batchItems.Count > 0)
        {
            ShowMessage("没有入队任务", "所有文件都被跳过或参数无效。", InfoBarSeverity.Warning);
        }
    }

    private async Task StartFrameSequenceAsync()
    {
        var paths = Files.Select(file => file.FullPath).ToList();
        if (paths.Count == 0)
        {
            ShowMessage("没有输入文件", "请先导入视频。", InfoBarSeverity.Warning);
            return;
        }

        if (toolchain.GetFfmpegProblem() is { } problem)
        {
            ShowMessage("未找到 ffmpeg", problem, InfoBarSeverity.Error);
            return;
        }

        FrameSequenceSettings sequenceSettings;
        try
        {
            sequenceSettings = BuildFrameSequenceSettings();
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            ShowMessage("参数无效", exception.Message, InfoBarSeverity.Error);
            return;
        }

        var layout = GetLayout();
        var sourceMode = outputUsesSourceDirectory;
        if (!PreserveStructure || sourceMode)
        {
            layout = layout with { CanMirror = false };
        }

        var sharedOutputDirectory = ResolveOutputBaseDirectory();
        var policy = SelectedConflict?.Value ?? OutputConflictPolicy.Rename;
        foreach (var path in paths)
        {
            var row = FindRow(path);
            if (row is null)
            {
                continue;
            }

            if (IsRejectedInput(path, out var rejection))
            {
                row.StatusText = "不支持";
                ShowMessage("不支持的输入", rejection, InfoBarSeverity.Warning);
                continue;
            }

            ImageFrameSequenceTarget target;
            try
            {
                target = ImageFrameSequencePlanner.Plan(
                    layout,
                    sourceMode ? ResolveFileOutputDirectory(path) : sharedOutputDirectory,
                    path,
                    RenderTemplate(FramePattern, path),
                    policy);
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or InvalidOperationException)
            {
                row.StatusText = "参数错误";
                ShowMessage("无法拆帧", $"{row.FileName}：{exception.Message}", InfoBarSeverity.Error);
                continue;
            }

            if (target.Action == OutputPlanAction.Skip)
            {
                row.StatusText = "已存在，跳过";
                row.Percent = 100;
                continue;
            }

            var patternDirectory = Path.GetDirectoryName(target.PatternPath);
            if (!string.IsNullOrEmpty(patternDirectory))
            {
                Directory.CreateDirectory(patternDirectory);
            }

            var jobSettings = sequenceSettings with
            {
                StillImageDurationSeconds = IsStillInput(path) ? ClampStillDuration() : null,
            };
            ImageJobPlan plan;
            try
            {
                plan = jobBuilder.BuildFrameSequence(path, target.PatternPath, jobSettings);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                row.StatusText = "参数错误";
                ShowMessage("无法拆帧", $"{row.FileName}：{exception.Message}", InfoBarSeverity.Error);
                continue;
            }

            var succeeded = await RunFrameSequenceAsync(row, plan);
            if (succeeded
                && sequenceSettings.FrameFormat == ImageFormat.Png
                && sequenceSettings.Metadata == ImageMetadataPolicy.Strip)
            {
                try
                {
                    row.StatusText = "清除元数据";
                    var stripped = await Task
                        .Run(() => ImageMetadataStripper.StripPngSequence(target.PatternPath, PngMetadataStripMode.All))
                        .ConfigureAwait(true);
                    row.Percent = 100;
                    row.StatusText = stripped > 0 ? "完成（已清除元数据）" : "完成";
                }
                catch (Exception exception)
                {
                    row.StatusText = "完成（元数据未清除）";
                    ShowMessage("元数据清除失败", $"{row.FileName}：{exception.Message}", InfoBarSeverity.Error);
                }
            }
        }

        StatusMessage = "拆帧任务已运行完毕。";
    }

    private async Task<bool> RunFrameSequenceAsync(MediaFileRowViewModel row, ImageJobPlan plan)
    {
        row.StatusText = "拆帧中";
        row.Percent = 0;
        var duration = probes.TryGetValue(row.FullPath, out var info) ? info.Duration : null;
        var parser = new FfmpegProgressParser();
        var progress = new Progress<ProcessOutputLine>(line =>
        {
            if (line.Stream != ProcessStream.StandardOutput)
            {
                return;
            }

            var snapshot = parser.Feed(line.Text);
            if (snapshot?.OutTime is { } processed && duration is { TotalSeconds: > 0 } total)
            {
                row.Percent = Math.Clamp(processed.TotalSeconds / total.TotalSeconds * 100, 0, 100);
            }
        });

        try
        {
            var startedAt = DateTimeOffset.UtcNow;
            var result = await processRunner
                .RunAsync(new ProcessRunRequest(toolchain.FfmpegExecutable, plan.Arguments), progress)
                .ConfigureAwait(true);
            if (result.Succeeded)
            {
                row.Percent = 100;
                row.StatusText = "完成";
                return true;
            }

            var failure = DescribeFailure(result, row.FullPath, plan.Definition.OutputPath, plan.Arguments, startedAt, "拆帧失败");
            row.StatusText = "失败";
            ShowMessage(failure.Title, failure.Message, InfoBarSeverity.Error);
            return false;
        }
        catch (Exception exception)
        {
            row.StatusText = "失败";
            ShowMessage("拆帧失败", exception.Message, InfoBarSeverity.Error);
            return false;
        }
    }

    private async Task StartSequenceVideoAsync()
    {
        if (string.IsNullOrWhiteSpace(SequenceInputPattern) || !SequenceInputPattern.Contains('%'))
        {
            ShowMessage("缺少帧序列", "请输入带 %d 占位符的帧序列路径，例如 C:\frames\f_%05d.png。", InfoBarSeverity.Warning);
            return;
        }

        var token = batchCancellation.Token;
        SequenceVideoSettings sequenceSettings;
        try
        {
            sequenceSettings = BuildSequenceVideoSettings(null);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            ShowMessage("参数无效", exception.Message, InfoBarSeverity.Error);
            return;
        }

        string? palettePath = null;
        if (sequenceSettings.Format == ImageSequenceVideoFormat.Gif
            && sequenceSettings.PaletteMode == ImagePaletteMode.Reuse)
        {
            palettePath = await GeneratePaletteAsync(
                SequenceInputPattern,
                new AnimationSettings
                {
                    FrameRate = sequenceSettings.FrameRate,
                    Width = sequenceSettings.Width,
                    PaletteColors = sequenceSettings.PaletteColors,
                    PaletteMode = ImagePaletteMode.GeneratePerJob,
                },
                token);
            if (palettePath is null)
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }

                ShowMessage(
                    "调色板生成失败",
                    "已改为在合成任务内生成调色板，继续合成。",
                    InfoBarSeverity.Warning);
                sequenceSettings = sequenceSettings with
                {
                    PaletteMode = ImagePaletteMode.GeneratePerJob,
                    PalettePath = null,
                };
            }
            else
            {
                lastPalettePath = palettePath;
                sequenceSettings = sequenceSettings with { PalettePath = palettePath };
            }
        }

        var policy = SelectedConflict?.Value ?? OutputConflictPolicy.Rename;
        ImageSequenceOutputTarget target;
        try
        {
            target = ImageSequenceOutputPlanner.Plan(
                outputPlanner,
                SequenceInputPattern,
                ResolveOutputBaseDirectory(),
                SanitizeName(SequenceOutputName),
                ExtensionForSequenceVideo(),
                policy);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or InvalidOperationException)
        {
            if (palettePath is not null)
            {
                TryDeleteFile(palettePath);
                lastPalettePath = null;
            }

            ShowMessage("无法规划输出", exception.Message, InfoBarSeverity.Error);
            return;
        }

        if (target.Action == OutputPlanAction.Skip)
        {
            if (palettePath is not null)
            {
                TryDeleteFile(palettePath);
                lastPalettePath = null;
            }

            StatusMessage = "输出已存在，已跳过。";
            return;
        }

        var temporaryPath = target.OutputPath + ".part";
        ImageJobPlan plan;
        try
        {
            plan = jobBuilder.BuildSequenceVideo(SequenceInputPattern, temporaryPath, sequenceSettings);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            if (palettePath is not null)
            {
                TryDeleteFile(palettePath);
                lastPalettePath = null;
            }

            ShowMessage("无法创建任务", exception.Message, InfoBarSeverity.Error);
            return;
        }

        await RunSequenceVideoAsync(plan, temporaryPath, target.OutputPath).ConfigureAwait(true);

        if (palettePath is not null)
        {
            TryDeleteFile(palettePath);
            lastPalettePath = null;
        }
    }

    private async Task RunSequenceVideoAsync(ImageJobPlan plan, string temporaryPath, string outputPath)
    {
        if (toolchain.GetFfmpegProblem() is { } problem)
        {
            ShowMessage("未找到 ffmpeg", problem, InfoBarSeverity.Error);
            return;
        }

        StatusMessage = "正在合成帧序列…";
        var startedAt = DateTimeOffset.UtcNow;
        try
        {
            var result = await processRunner
                .RunAsync(
                    new ProcessRunRequest(toolchain.FfmpegExecutable, plan.Arguments),
                    cancellationToken: batchCancellation.Token)
                .ConfigureAwait(true);

            if (result.WasCanceled)
            {
                TryDeleteFile(temporaryPath);
                StatusMessage = "已取消。";
                return;
            }

            if (!result.Succeeded)
            {
                TryDeleteFile(temporaryPath);
                var failure = DescribeFailure(result, plan.Definition.InputPath, outputPath, plan.Arguments, startedAt, "合成失败");
                ShowMessage(failure.Title, failure.Message, InfoBarSeverity.Error);
                return;
            }

            if (!File.Exists(temporaryPath))
            {
                ShowMessage("合成失败", "ffmpeg 完成但没有生成输出文件。", InfoBarSeverity.Error);
                return;
            }

            File.Move(temporaryPath, outputPath, overwrite: true);

            if (plan.PngMetadataStrip is { } mode)
            {
                try
                {
                    await Task
                        .Run(() => ImageMetadataStripper.StripPng(outputPath, mode))
                        .ConfigureAwait(true);
                }
                catch (Exception exception)
                {
                    ShowMessage(
                        "元数据清除失败",
                        $"{Path.GetFileName(outputPath)}：{exception.Message}",
                        InfoBarSeverity.Error);
                    return;
                }
            }

            StatusMessage = "帧序列合成完成。";
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(temporaryPath);
            StatusMessage = "已取消。";
        }
        catch (Exception exception)
        {
            // The encode finished (the temporary file is the result); only a failed encode or a
            // cancellation may delete it, so a failed move/strip surfaces the error without data loss.
            ShowMessage("合成失败", exception.Message, InfoBarSeverity.Error);
        }
    }

    private async Task StartRenameAsync()
    {
        var paths = Files.Select(file => file.FullPath).ToList();
        if (paths.Count == 0)
        {
            ShowMessage("没有输入文件", "请先导入文件。", InfoBarSeverity.Warning);
            return;
        }

        var layout = GetLayout();
        var outputDirectory = ResolveOutputBaseDirectory();
        var sourceMode = outputUsesSourceDirectory;
        var policy = SelectedConflict?.Value ?? OutputConflictPolicy.Rename;
        var sources = new HashSet<string>(paths, PathComparer);
        var planned = new HashSet<string>(PathComparer);
        var rows = paths
            .Select(path => (Path: path, Row: FindRow(path)))
            .ToList();
        var finalPaths = paths.ToArray();
        var renamed = 0;

        await Task.Run(() =>
        {
            for (var index = 0; index < rows.Count; index++)
            {
                var (path, row) = rows[index];
                if (row is null)
                {
                    continue;
                }

                var directory = sourceMode
                    ? ResolveOutputDirectory(path).Directory
                    : ResolveTargetDirectory(path, layout, outputDirectory);
                var intended = Path.Combine(
                    directory,
                    RenderTemplate(OutputTemplate, path) + Path.GetExtension(path));
                if (PathsEqual(path, intended))
                {
                    dispatcher.TryEnqueue(() => row.StatusText = "名称未改变");
                    continue;
                }

                OutputPlan plan;
                try
                {
                    plan = outputPlanner.Plan(new OutputPlanRequest(
                        path,
                        directory,
                        OutputTemplate,
                        Path.GetExtension(path),
                        policy));
                }
                catch (Exception exception) when (exception is IOException or ArgumentException)
                {
                    dispatcher.TryEnqueue(() =>
                    {
                        row.StatusText = "失败";
                        ShowMessage("重命名失败", $"{row.FileName}：{exception.Message}", InfoBarSeverity.Error);
                    });
                    continue;
                }

                if (plan.Action == OutputPlanAction.Skip)
                {
                    dispatcher.TryEnqueue(() =>
                    {
                        row.StatusText = "已存在，跳过";
                        row.Percent = 100;
                    });
                    continue;
                }

                var target = plan.OutputPath;
                if (planned.Contains(target)
                    || PathsEqual(path, target)
                    || (sources.Contains(target) && !PathsEqual(path, target)))
                {
                    var unique = MakeUniqueTarget(target, planned, sources, path);
                    if (unique is null)
                    {
                        dispatcher.TryEnqueue(() => row.StatusText = "名称冲突");
                        continue;
                    }

                    target = unique;
                }

                planned.Add(target);
                try
                {
                    var targetDirectory = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(targetDirectory))
                    {
                        Directory.CreateDirectory(targetDirectory);
                    }

                    File.Move(path, target, overwrite: policy == OutputConflictPolicy.Overwrite);
                    finalPaths[index] = target;
                    renamed++;
                    dispatcher.TryEnqueue(() =>
                    {
                        row.Percent = 100;
                        row.StatusText = "已重命名";
                    });
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    dispatcher.TryEnqueue(() =>
                    {
                        row.StatusText = "失败";
                        ShowMessage("重命名失败", $"{row.FileName}：{exception.Message}", InfoBarSeverity.Error);
                    });
                }
            }
        }).ConfigureAwait(true);

        if (renamed > 0)
        {
            Files.Clear();
            AddFiles(finalPaths);
        }

        StatusMessage = $"已重命名 {renamed} 个文件。";
    }

    private async Task<string?> GeneratePaletteAsync(
        string inputPath,
        AnimationSettings animation,
        CancellationToken cancellationToken)
    {
        if (toolchain.GetFfmpegProblem() is { } problem)
        {
            ShowMessage("未找到 ffmpeg", problem, InfoBarSeverity.Error);
            return null;
        }

        var palettePath = Path.Combine(
            ResolveOutputDirectory(inputPath).Directory,
            $".ffmeowpeg-palette-{Guid.NewGuid():N}.png");
        var paletteSettings = animation with
        {
            PaletteMode = ImagePaletteMode.GeneratePerJob,
            PalettePath = null,
        };
        var plan = jobBuilder.BuildPalette(inputPath, palettePath, paletteSettings);
        var row = FindRow(inputPath);
        if (!TryEnqueue(plan, row, "生成调色板", out var jobId))
        {
            return null;
        }

        StatusMessage = "正在生成调色板…";
        var state = await WaitForJobAsync(jobId, cancellationToken).ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested)
        {
            _ = DeleteWhenDoneAsync(palettePath, jobId);
            return null;
        }

        if (state != JobState.Completed || !File.Exists(palettePath))
        {
            ShowMessage("调色板生成失败", "没有生成调色板文件，动图任务未入队。", InfoBarSeverity.Error);
            return null;
        }

        return palettePath;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private async Task DeleteWhenDoneAsync(string path, Guid jobId)
    {
        await WaitForJobAsync(jobId, CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private async Task CleanupPaletteAsync(
        string palettePath,
        IReadOnlyList<Guid> jobIds,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (var jobId in jobIds)
            {
                await WaitForJobAsync(jobId, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
        }

        try
        {
            if (File.Exists(palettePath))
            {
                File.Delete(palettePath);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private async Task<JobState> WaitForJobAsync(Guid jobId, CancellationToken cancellationToken)
    {
        if (aggregator.GetJobProgress(jobId) is { } current && IsTerminal(current.State))
        {
            return current.State;
        }

        var completion = new TaskCompletionSource<JobState>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? sender, JobProgress progress)
        {
            if (progress.JobId == jobId && IsTerminal(progress.State))
            {
                completion.TrySetResult(progress.State);
            }
        }

        aggregator.JobProgressChanged += Handler;
        try
        {
            using var registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
            if (aggregator.GetJobProgress(jobId) is { } latest && IsTerminal(latest.State))
            {
                completion.TrySetResult(latest.State);
            }

            return await completion.Task.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return JobState.Cancelled;
        }
        finally
        {
            aggregator.JobProgressChanged -= Handler;
        }
    }

    private static bool IsTerminal(JobState state) =>
        state is JobState.Completed or JobState.Failed or JobState.Cancelled or JobState.Skipped;

    private bool TryEnqueue(
        ImageJobPlan plan,
        MediaFileRowViewModel? row,
        string queuedStatus,
        out Guid jobId,
        PendingPngStrip? pendingStrip = null)
    {
        jobId = Guid.Empty;
        try
        {
            jobId = queue.Enqueue(plan.Definition);
            if (row is not null)
            {
                row.StatusText = queuedStatus;
                row.Percent = 0;
                rowsByJob[jobId] = row;
            }

            if (pendingStrip is not null)
            {
                pendingPngStrips[jobId] = pendingStrip;
            }

            if (aggregator.GetJobProgress(jobId) is { } progress)
            {
                ApplyProgress(progress);
            }

            return true;
        }
        catch (FileNotFoundException exception)
        {
            ShowMessage("未找到 ffmpeg", exception.Message, InfoBarSeverity.Error);
            return false;
        }
        catch (Exception exception)
        {
            ShowMessage("入队失败", exception.Message, InfoBarSeverity.Error);
            return false;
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
        var hasRow = rowsByJob.TryGetValue(progress.JobId, out var row);

        if (progress.State is JobState.Failed or JobState.Cancelled or JobState.Skipped)
        {
            pendingPngStrips.Remove(progress.JobId);
        }

        if (progress.State == JobState.Completed
            && pendingPngStrips.Remove(progress.JobId, out var strip))
        {
            if (hasRow)
            {
                row!.Percent = 100;
                row.StatusText = "清除元数据";
            }

            _ = StripMetadataAsync(row, strip.Path, strip.Mode);
            return;
        }

        if (!hasRow)
        {
            return;
        }

        row!.Percent = Math.Clamp(progress.Percent, 0, 100);
        row.StatusText = progress.State switch
        {
            JobState.Pending => "待处理",
            JobState.Probing => "探测",
            JobState.Queued => "排队",
            JobState.Running => "处理中",
            JobState.Completed => "完成",
            JobState.Skipped => "跳过",
            JobState.Cancelled => "已取消",
            JobState.Failed => "失败",
            _ => "处理中",
        };

        if (progress.State == JobState.Completed)
        {
            row.Percent = 100;
        }
        else if (progress.State == JobState.Failed)
        {
            row.Percent = 0;
            ShowMessage("任务失败", $"{row.FileName}：{progress.Message ?? "ffmpeg 返回错误"}", InfoBarSeverity.Error);
        }
    }

    private async Task StripMetadataAsync(MediaFileRowViewModel? row, string path, PngMetadataStripMode mode)
    {
        try
        {
            var changed = await Task.Run(() => ImageMetadataStripper.StripPng(path, mode)).ConfigureAwait(true);
            if (row is not null)
            {
                row.Percent = 100;
                row.StatusText = changed ? "完成（已清除元数据）" : "完成";
            }

        }
        catch (Exception exception)
        {
            if (row is not null)
            {
                row.Percent = 100;
                row.StatusText = "完成（元数据未清除）";
            }

            ShowMessage(
                "元数据清除失败",
                $"{row?.FileName ?? Path.GetFileName(path)}：{exception.Message}",
                InfoBarSeverity.Error);
        }
    }

    private sealed record PendingPngStrip(string Path, PngMetadataStripMode Mode);

    private void ResetRows()
    {
        foreach (var row in Files)
        {
            row.StatusText = "待处理";
            row.Percent = 0;
        }

        rowsByJob.Clear();
    }

    private void ShowMessage(string title, string message, InfoBarSeverity severity)
    {
        PanelMessageTitle = title;
        PanelMessage = message;
        PanelMessageSeverity = severity;
        IsPanelMessageOpen = true;
    }

    private void ClosePanelMessage() => IsPanelMessageOpen = false;

    private ImageSettings BuildImageSettings() => new()
    {
        Format = SelectedFormat?.Format ?? ImageFormat.Jpeg,
        Quality = ClampInt(Quality, 1, 100, 90),
        Lossless = IsLossless,
        Progressive = IsProgressive,
        ChromaSubsampling = SelectedChroma?.Value ?? ImageChromaSubsampling.Auto,
        Resize = BuildResize(),
        Crop = BuildCrop(),
        RotationDegrees = SelectedRotation?.Value ?? 0,
        ExifOrientation = SelectedExif?.Value ?? ImageExifOrientation.Auto,
        Dpi = Dpi > 0 ? ClampInt(Dpi, 1, 65535, 300) : null,
        Metadata = PreserveMetadata ? ImageMetadataPolicy.Preserve : ImageMetadataPolicy.Strip,
    };

    private AnimationSettings BuildAnimationSettings(string? palettePath, string? inputPath = null)
    {
        var format = SelectedAnimatedFormat?.Value ?? ImageAnimatedFormat.Gif;
        var reusePalette = format == ImageAnimatedFormat.Gif
            && SelectedPaletteMode?.Value == ImagePaletteMode.Reuse;
        return new AnimationSettings
        {
            Format = format,
            FrameRate = ClampRate(FrameRate),
            LoopCount = ClampInt(LoopCount, 0, 1000, 0),
            PaletteColors = ClampInt(PaletteColors, 2, 256, 256),
            PaletteMode = reusePalette ? ImagePaletteMode.Reuse : ImagePaletteMode.GeneratePerJob,
            PalettePath = reusePalette ? palettePath : null,
            Width = ResizeWidth > 0 ? (int)Math.Round(ResizeWidth) : null,
            Quality = ClampInt(Quality, 1, 100, 90),
            Lossless = IsLossless && format == ImageAnimatedFormat.WebP,
            StillImageDurationSeconds = inputPath is not null && IsStillInput(inputPath)
                ? ClampStillDuration()
                : null,
            Metadata = PreserveMetadata ? ImageMetadataPolicy.Preserve : ImageMetadataPolicy.Strip,
        };
    }

    private static readonly HashSet<string> StillInputExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".avif", ".tif", ".tiff", ".bmp", ".gif", ".jxl", ".ico",
    };

    private bool IsStillInput(string path)
    {
        if (probes.TryGetValue(path, out var info))
        {
            return ImageInputClassifier.IsStillImage(info);
        }

        return StillInputExtensions.Contains(Path.GetExtension(path));
    }

    private double ClampStillDuration()
    {
        var value = StillImageDuration;
        if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
        {
            return 3;
        }

        return Math.Clamp(value, 0.1, 3600);
    }

    private string? MakeUniqueTarget(
        string target,
        HashSet<string> planned,
        HashSet<string> sources,
        string inputPath)
    {
        var directory = Path.GetDirectoryName(target) ?? string.Empty;
        var fileName = Path.GetFileName(target);
        var dot = fileName.LastIndexOf('.');
        var stem = dot <= 0 ? fileName : fileName[..dot];
        var extension = dot <= 0 ? string.Empty : fileName[dot..];

        for (var index = 2; index < 10000; index++)
        {
            var candidate = Path.Combine(directory, $"{stem} ({index}){extension}");
            if (planned.Contains(candidate))
            {
                continue;
            }

            if (sources.Contains(candidate) && !PathsEqual(inputPath, candidate))
            {
                continue;
            }

            return candidate;
        }

        return null;
    }

    private FrameSequenceSettings BuildFrameSequenceSettings()
    {
        var format = SelectedFormat?.Format ?? ImageFormat.Png;
        if (format is ImageFormat.Gif or ImageFormat.Avif)
        {
            throw new NotSupportedException("帧序列请选择 JPG/PNG/WebP/TIFF/BMP/JXL 作为逐帧格式。");
        }

        return new FrameSequenceSettings
        {
            FrameFormat = format,
            FrameRate = ClampRate(FrameRate),
            StartNumber = ClampInt(FrameStartNumber, 0, 1000000, 1),
            Width = ResizeWidth > 0 ? (int)Math.Round(ResizeWidth) : null,
            Quality = ClampInt(Quality, 1, 100, 90),
            Crop = BuildCrop(),
            RotationDegrees = SelectedRotation?.Value ?? 0,
            Metadata = PreserveMetadata ? ImageMetadataPolicy.Preserve : ImageMetadataPolicy.Strip,
        };
    }

    private SequenceVideoSettings BuildSequenceVideoSettings(string? palettePath)
    {
        var format = SelectedSequenceFormat?.Value ?? ImageSequenceVideoFormat.Mp4;
        return new SequenceVideoSettings
        {
            Format = format,
            FrameRate = ClampRate(FrameRate),
            Width = ResizeWidth > 0 ? (int)Math.Round(ResizeWidth) : null,
            Crf = ClampInt(SequenceCrf, 0, 51, 20),
            Quality = ClampInt(Quality, 1, 100, 90),
            LoopCount = ClampInt(LoopCount, 0, 1000, 0),
            PaletteColors = ClampInt(PaletteColors, 2, 256, 256),
            PaletteMode = format == ImageSequenceVideoFormat.Gif
                ? SelectedPaletteMode?.Value ?? ImagePaletteMode.GeneratePerJob
                : ImagePaletteMode.GeneratePerJob,
            PalettePath = palettePath,
            Lossless = IsLossless && format == ImageSequenceVideoFormat.WebP,
            Metadata = PreserveMetadata ? ImageMetadataPolicy.Preserve : ImageMetadataPolicy.Strip,
        };
    }

    private ImageResize? BuildResize()
    {
        if (ResizePercent > 0)
        {
            return new ImageResize(Percent: ClampInt(ResizePercent, 1, 1000, 100));
        }

        var width = ResizeWidth > 0 ? (int)Math.Round(ResizeWidth) : (int?)null;
        var height = ResizeHeight > 0 ? (int)Math.Round(ResizeHeight) : (int?)null;
        return width is null && height is null
            ? null
            : new ImageResize(width, height, NoUpscale: NoUpscale, Fit: SelectedFit?.Value ?? ImageFitMode.Fit);
    }

    private ImageCrop? BuildCrop() =>
        CropWidth > 0 && CropHeight > 0
            ? new ImageCrop(
                (int)Math.Max(0, Math.Round(CropX)),
                (int)Math.Max(0, Math.Round(CropY)),
                (int)Math.Round(CropWidth),
                (int)Math.Round(CropHeight))
            : null;

    private MediaFileRowViewModel? FindRow(string path) =>
        rowsByPath.TryGetValue(path, out var row) ? row : null;

    private string ResolveTargetDirectory(string inputPath, ImageSourceLayout layout, string outputDirectory)
    {
        if (PreserveStructure && layout.CanMirror)
        {
            var entry = layout.Entries.FirstOrDefault(item => PathsEqual(item.InputPath, inputPath));
            if (entry is not null && entry.RelativeDirectory.Length > 0)
            {
                return Path.Combine(outputDirectory, entry.RelativeDirectory);
            }
        }

        return outputDirectory;
    }

    private string ExtensionForCurrentMode() => Mode switch
    {
        ImagePageMode.Animated => ExtensionForAnimated(),
        ImagePageMode.FrameSequence => SelectedFormat?.Extension ?? ".png",
        ImagePageMode.SequenceVideo => ExtensionForSequenceVideo(),
        _ => ExtensionForStill(),
    };

    private string ExtensionForStill() => SelectedFormat?.Extension ?? ".jpg";

    private string ExtensionForAnimated() => SelectedAnimatedFormat?.Value switch
    {
        ImageAnimatedFormat.WebP => ".webp",
        ImageAnimatedFormat.Apng => ".png",
        _ => ".gif",
    };

    private string ExtensionForSequenceVideo() => SelectedSequenceFormat?.Value switch
    {
        ImageSequenceVideoFormat.Gif => ".gif",
        ImageSequenceVideoFormat.WebP => ".webp",
        ImageSequenceVideoFormat.Apng => ".png",
        _ => ".mp4",
    };

    private static string RenderTemplate(string template, string inputPath)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return "output";
        }

        var fileName = Path.GetFileName(inputPath);
        var name = Path.GetFileNameWithoutExtension(inputPath);
        var parent = Path.GetFileName(Path.GetDirectoryName(inputPath) ?? string.Empty);
        var rendered = template
            .Replace("{name}", name, StringComparison.Ordinal)
            .Replace("{filename}", fileName, StringComparison.Ordinal)
            .Replace("{ext}", Path.GetExtension(inputPath).TrimStart('.'), StringComparison.Ordinal)
            .Replace("{parent}", parent, StringComparison.Ordinal);
        return rendered.Length == 0 ? "output" : rendered;
    }

    private static string SanitizeName(string value)
    {
        var trimmed = string.IsNullOrWhiteSpace(value) ? "sequence" : value.Trim();
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            trimmed = trimmed.Replace(invalid, '_');
        }

        return trimmed.Length == 0 ? "sequence" : trimmed;
    }

    private static int ClampInt(double value, int minimum, int maximum, int fallback)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return fallback;
        }

        return Math.Clamp((int)Math.Round(value), minimum, maximum);
    }

    private static double ClampRate(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
        {
            return 15;
        }

        return Math.Clamp(value, 0.01, 240);
    }

    private static string FormatDuration(TimeSpan? duration)
    {
        if (duration is not { } value || value <= TimeSpan.Zero)
        {
            return "—";
        }

        return value.TotalHours >= 1
            ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}"
            : $"{value.Minutes:00}:{value.Seconds:00}";
    }

    private FailurePresentation DescribeFailure(
        ProcessRunResult result,
        string inputPath,
        string? outputPath,
        IReadOnlyList<string> arguments,
        DateTimeOffset startedAt,
        string fallbackTitle)
    {
        var presentation = JobFailureReport.DescribeProcessFailure(
            result,
            Guid.NewGuid(),
            inputPath,
            outputPath,
            toolchain.FfmpegExecutable,
            arguments,
            startedAt,
            fallbackTitle,
            toolchain.JobLogs);
        return new FailurePresentation(presentation.Title, presentation.Message);
    }

    private sealed record FailurePresentation(string Title, string Message);

    private static bool IsRejectedInput(string path, out string rejection)
    {
        rejection = string.Empty;
        var extension = Path.GetExtension(path);
        if (!RejectedInputExtensions.Contains(extension))
        {
            return false;
        }

        var resolution = ImageFormatCatalog.ResolveExtension(extension);
        rejection = resolution.Rejection ?? "当前 ffmpeg 构建无法处理该格式。";
        return true;
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), PathComparison);

    private static Visibility VisibleWhen(bool condition) =>
        condition ? Visibility.Visible : Visibility.Collapsed;

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
