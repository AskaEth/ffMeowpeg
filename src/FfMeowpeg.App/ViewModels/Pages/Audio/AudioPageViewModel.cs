using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FfMeowpeg.App.Services;
using FfMeowpeg.App.ViewModels.Pages;
using FfMeowpeg.Core.Audio;
using FfMeowpeg.Core.Contracts;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FfMeowpeg.App.ViewModels.Pages.Audio;

public sealed record AudioFormatOption(AudioFormat Format, string Label)
{
    public override string ToString() => Label;
}

public sealed record AudioIntOption(int? Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record AudioLoudnessOption(AudioLoudnessMode Mode, AudioLoudnessPass Pass, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Audio page state: probing, the parameter panel, the argv preview and the enqueue/progress loop.
/// </summary>
public sealed partial class AudioPageViewModel : MediaPageViewModelBase
{
    /// <summary>Audio files plus video containers, so "extract audio track" can pick a video input.</summary>
    private static readonly IReadOnlySet<string> AcceptedAudioAndVideo = new HashSet<string>(
        MediaExtensions.Audio.Concat(MediaExtensions.Video),
        StringComparer.OrdinalIgnoreCase);

    private readonly IJobQueue jobQueue;
    private readonly IMediaProbe mediaProbe;
    private readonly IProgressAggregator progressAggregator;
    private readonly IProcessRunner processRunner;
    private readonly MediaToolchain toolchain;
    private readonly DispatcherQueue dispatcher;
    private readonly DispatcherQueueTimer refreshTimer;
    private readonly Dictionary<string, MediaInfo> mediaInfos = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, MediaFileRowViewModel> jobRows = [];
    private readonly HashSet<MediaFileRowViewModel> enqueuedRows = [];
    private List<string> cachedSourcePaths = [];
    private SourceRoot? cachedSourceRoot;
    private int filesVersion;
    private int cachedSourceVersion = -1;
    private bool resetStructureDefault;
    private bool refreshing;
    private string? outputDirectoryWarning;
    private bool outputUsesSourceDirectory;

    public AudioPageViewModel(
        IJobQueue jobQueue,
        IMediaProbe mediaProbe,
        IProgressAggregator progressAggregator,
        IProcessRunner processRunner,
        MediaToolchain toolchain,
        ISettingsService settingsService,
        DispatcherQueue dispatcher)
        : base(
            settingsService,
            "音频",
            "格式转换、音轨提取与响度标准化",
            "\uE8D6",
            "尚未导入音频",
            "拖入音频或文件夹，也可以从视频提取音轨。",
            "选择音频")
    {
        this.jobQueue = jobQueue ?? throw new ArgumentNullException(nameof(jobQueue));
        this.mediaProbe = mediaProbe ?? throw new ArgumentNullException(nameof(mediaProbe));
        this.progressAggregator = progressAggregator ?? throw new ArgumentNullException(nameof(progressAggregator));
        this.processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        this.toolchain = toolchain ?? throw new ArgumentNullException(nameof(toolchain));
        this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        FormatOptions =
        [
            new(AudioFormat.Mp3, "MP3"),
            new(AudioFormat.Aac, "AAC (M4A)"),
            new(AudioFormat.Opus, "Opus"),
            new(AudioFormat.Flac, "FLAC"),
            new(AudioFormat.Alac, "ALAC"),
            new(AudioFormat.Wav, "WAV"),
            new(AudioFormat.Aiff, "AIFF"),
        ];
        SampleRateOptions =
        [
            new(null, "原始"),
            new(32000, "32 kHz"),
            new(44100, "44.1 kHz"),
            new(48000, "48 kHz"),
            new(96000, "96 kHz"),
            new(192000, "192 kHz"),
        ];
        ChannelOptions =
        [
            new(null, "原始"),
            new(1, "单声道"),
            new(2, "立体声（5.1 自动下混）"),
            new(6, "5.1"),
        ];
        BitDepthOptions =
        [
            new(null, "自动"),
            new(16, "16-bit"),
            new(24, "24-bit"),
            new(32, "32-bit"),
        ];
        LoudnessOptions =
        [
            new(AudioLoudnessMode.None, AudioLoudnessPass.Single, "不做响度处理"),
            new(AudioLoudnessMode.EbuR128, AudioLoudnessPass.Single, "EBU R128 单遍"),
            new(AudioLoudnessMode.EbuR128, AudioLoudnessPass.TwoPass, "EBU R128 两遍分析"),
            new(AudioLoudnessMode.Peak, AudioLoudnessPass.Single, "峰值归一化"),
        ];

        SelectedFormat = FormatOptions[0];
        SelectedSampleRate = SampleRateOptions[0];
        SelectedChannels = ChannelOptions[0];
        SelectedBitDepth = BitDepthOptions[0];
        SelectedLoudness = LoudnessOptions[0];

        Files.CollectionChanged += OnFilesChanged;
        progressAggregator.JobProgressChanged += OnJobProgressChanged;
        settingsService.Changed += OnSettingsChanged;
        PropertyChanged += OnViewModelPropertyChanged;

        refreshTimer = dispatcher.CreateTimer();
        refreshTimer.Interval = TimeSpan.FromMilliseconds(150);
        refreshTimer.IsRepeating = false;
        refreshTimer.Tick += OnRefreshTimerTick;

        QuickPresets.Configure(
            () => (SelectedFormat, IsVbr, BitrateKbps, SelectedSampleRate, SelectedChannels, SelectedBitDepth),
            state =>
            {
                SelectedFormat = state.SelectedFormat;
                IsVbr = state.IsVbr;
                BitrateKbps = state.BitrateKbps;
                SelectedSampleRate = state.SelectedSampleRate;
                SelectedChannels = state.SelectedChannels;
                SelectedBitDepth = state.SelectedBitDepth;
            },
            ("通用 MP3", "192 kbps · 双声道", "MP3，44.1 kHz 立体声，兼顾体积与兼容性",
                () => SetEncoding(AudioFormat.Mp3, 192, 44100, 2)),
            ("轻量 AAC", "M4A · 128 kbps", "AAC，48 kHz 立体声，适合日常分享",
                () => SetEncoding(AudioFormat.Aac, 128, 48000, 2)),
            ("语音压缩", "MP3 · 64 kbps", "单声道，32 kHz，适合会议和录音",
                () => SetEncoding(AudioFormat.Mp3, 64, 32000, 1)),
            ("无损 FLAC", "保留采样率与声道", "保留原采样率和声道，位深自动选择，码率由音频内容决定",
                () => SetEncoding(AudioFormat.Flac, null, null, null)));

        RefreshDerivedState();
    }

    private void SetEncoding(AudioFormat format, int? bitrate, int? sampleRate, int? channels)
    {
        SelectedFormat = FormatOptions.First(item => item.Format == format);
        if (bitrate is { } target)
        {
            IsVbr = false;
            BitrateKbps = target;
        }

        SelectedSampleRate = SampleRateOptions.First(item => item.Value == sampleRate);
        SelectedChannels = ChannelOptions.First(item => item.Value == channels);
        SelectedBitDepth = BitDepthOptions[0];
    }

    public IReadOnlyList<AudioFormatOption> FormatOptions { get; }

    public IReadOnlyList<AudioIntOption> SampleRateOptions { get; }

    public IReadOnlyList<AudioIntOption> ChannelOptions { get; }

    public IReadOnlyList<AudioIntOption> BitDepthOptions { get; }

    public IReadOnlyList<AudioLoudnessOption> LoudnessOptions { get; }

    public override IReadOnlySet<string> AcceptedExtensions => AcceptedAudioAndVideo;

    public override IRelayCommand StartCommand => EnqueueCommand;

    public bool CanEnqueue => HasFiles && !IsBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BitDepthEnabled))]
    [NotifyPropertyChangedFor(nameof(BitrateModeVisibility))]
    [NotifyPropertyChangedFor(nameof(LosslessHintVisibility))]
    [NotifyPropertyChangedFor(nameof(VbrQualityVisibility))]
    [NotifyPropertyChangedFor(nameof(BitrateEnabled))]
    [NotifyPropertyChangedFor(nameof(DisplayedBitrate))]
    private AudioFormatOption selectedFormat = new(AudioFormat.Mp3, "MP3");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VbrQualityVisibility))]
    [NotifyPropertyChangedFor(nameof(BitrateEnabled))]
    [NotifyPropertyChangedFor(nameof(DisplayedBitrate))]
    private bool isVbr;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayedBitrate))]
    private double bitrateKbps = 192;

    [ObservableProperty]
    private double vbrQuality = 2;

    [ObservableProperty]
    private AudioIntOption selectedSampleRate = new(null, "原始");

    [ObservableProperty]
    private AudioIntOption selectedChannels = new(null, "原始");

    [ObservableProperty]
    private AudioIntOption selectedBitDepth = new(null, "自动");

    public bool BitDepthEnabled => AudioFormatCatalog.SupportsBitDepth(SelectedFormat.Format);

    private bool UsesVbrQuality => IsVbr && SelectedFormat.Format is AudioFormat.Mp3 or AudioFormat.Aac;

    private bool SupportsBitrate => SelectedFormat.Format is AudioFormat.Mp3 or AudioFormat.Aac or AudioFormat.Opus;

    public bool BitrateEnabled => SupportsBitrate && !UsesVbrQuality;

    public Visibility BitrateModeVisibility => SupportsBitrate ? Visibility.Visible : Visibility.Collapsed;

    public Visibility LosslessHintVisibility => SupportsBitrate ? Visibility.Collapsed : Visibility.Visible;

    public Visibility VbrQualityVisibility => UsesVbrQuality ? Visibility.Visible : Visibility.Collapsed;

    // NaN is the WinUI NumberBox empty value. Preserve the user's last lossy target for switching back.
    public double DisplayedBitrate
    {
        get => BitrateEnabled ? BitrateKbps : double.NaN;
        set
        {
            if (BitrateEnabled)
            {
                BitrateKbps = value;
            }
        }
    }

    [ObservableProperty]
    private bool preserveSourceStructure;

    [ObservableProperty]
    private bool sourceStructureAvailable;

    [ObservableProperty]
    private string sourceStructureHint = "尚未导入文件。";

    [ObservableProperty]
    private AudioLoudnessOption selectedLoudness =
        new(AudioLoudnessMode.None, AudioLoudnessPass.Single, "不做响度处理");

    [ObservableProperty]
    private double targetLufs = -16;

    [ObservableProperty]
    private double truePeakDb = -1.5;

    [ObservableProperty]
    private bool enableTrim;

    [ObservableProperty]
    private double trimStartSeconds;

    [ObservableProperty]
    private double trimDurationSeconds;

    [ObservableProperty]
    private bool extractAudio;

    [ObservableProperty]
    private double audioStreamIndex;

    [ObservableProperty]
    private bool enableFadeIn;

    [ObservableProperty]
    private double fadeInSeconds = 1;

    [ObservableProperty]
    private bool enableFadeOut;

    [ObservableProperty]
    private double fadeOutSeconds = 1;

    [ObservableProperty]
    private bool enableDenoise;

    [ObservableProperty]
    private bool enableHighPass;

    [ObservableProperty]
    private double highPassHz = 80;

    [ObservableProperty]
    private bool enableLowPass;

    [ObservableProperty]
    private double lowPassHz = 12000;

    [ObservableProperty]
    private bool enableEqualizer;

    [ObservableProperty]
    private double lowEqGainDb;

    [ObservableProperty]
    private double highEqGainDb;

    [ObservableProperty]
    private bool enableCompressor;

    [ObservableProperty]
    private bool enableLimiter;

    [ObservableProperty]
    private bool enableTempo;

    [ObservableProperty]
    private double tempo = 1.0;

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

    [RelayCommand(CanExecute = nameof(CanEnqueue))]
    private async Task EnqueueAsync()
    {
        if (Files.Count == 0)
        {
            return;
        }

        IsBusy = true;
        IsErrorOpen = false;
        var builder = new AudioJobBuilder();
        var analyzer = new AudioLoudnessAnalyzer(processRunner, toolchain.FfmpegExecutable, toolchain.JobLogs);
        var warnings = new List<string>();
        var notices = new List<string>();
        var failures = new List<string>();
        string? fatalError = null;
        var queued = 0;

        try
        {
            foreach (var row in Files.ToList())
            {
                try
                {
                    var settings = CreateSettings();
                    var streamIndex = (int)Math.Round(AudioStreamIndex);
                    if (ExtractAudio && mediaInfos.TryGetValue(row.FullPath, out var mediaInfo))
                    {
                        var audioStreams = mediaInfo.Streams?
                            .Where(stream => stream.Kind == MediaStreamKind.Audio)
                            .ToList();
                        if (audioStreams is null || audioStreams.Count == 0)
                        {
                            throw new InvalidOperationException("未找到音频流，无法提取音轨。");
                        }

                        if (streamIndex >= audioStreams.Count)
                        {
                            throw new InvalidOperationException(
                                $"音轨序号 {streamIndex} 超出范围，文件只有 {audioStreams.Count} 条音轨。");
                        }
                    }

                    AudioLoudnessAnalysis? analysis = null;
                    var needsAnalysis = settings.Loudness.Mode == AudioLoudnessMode.Peak
                        || (settings.Loudness.Mode == AudioLoudnessMode.EbuR128
                            && settings.Loudness.Pass == AudioLoudnessPass.TwoPass);
                    if (needsAnalysis)
                    {
                        analysis = await analyzer.AnalyzeAsync(row.FullPath, settings.Loudness, settings.Trim);
                        if (analysis.Warning is { } warning)
                        {
                            warnings.Add($"{row.FileName}：{warning}");
                        }
                    }

                    var extension = AudioFormatCatalog.GetExtension(settings.Format);
                    var outputPlan = GetOutputPlan(row.FullPath, out var planWarning);
                    if (planWarning is not null && !notices.Contains(planWarning))
                    {
                        notices.Add(planWarning);
                    }

                    var outputPath = outputPlan.BuildOutputPath(
                        row.FullPath,
                        Path.GetFileNameWithoutExtension(row.FullPath),
                        extension);
                    var duration = ProbeDuration(row.FullPath);
                    var plan = ExtractAudio
                        ? builder.BuildExtractAudio(
                            row.FullPath,
                            outputPath,
                            settings,
                            streamIndex,
                            analysis,
                            duration)
                        : builder.BuildConversion(
                            row.FullPath,
                            outputPath,
                            settings,
                            analysis: analysis,
                            sourceDuration: duration);

                    var jobId = jobQueue.Enqueue(new JobDefinition(
                        MediaKind.Audio,
                        row.FullPath,
                        plan.OutputPath,
                        plan.Arguments));
                    jobRows[jobId] = row;
                    enqueuedRows.Add(row);
                    row.StatusText = "已入队";
                    row.Percent = 0;
                    if (progressAggregator.GetJobProgress(jobId) is { } snapshot)
                    {
                        ApplyJobProgress(snapshot);
                    }

                    queued++;
                }
                catch (FileNotFoundException exception)
                {
                    fatalError = exception.Message;
                    break;
                }
                catch (Exception exception)
                {
                    failures.Add($"{row.FileName}：{exception.Message}");
                }
            }
        }
        catch (Exception exception)
        {
            failures.Add("准备输出计划失败：" + exception.Message);
        }
        finally
        {
            IsBusy = false;
        }

        if (fatalError is not null)
        {
            failures.Insert(0, fatalError);
        }

        if (failures.Count > 0 || warnings.Count > 0 || notices.Count > 0)
        {
            var sections = new List<string>();
            if (failures.Count > 0)
            {
                sections.Add("未入队：\n" + string.Join("\n", failures));
            }

            if (notices.Count > 0)
            {
                sections.Add("输出目录：\n" + string.Join("\n", notices));
            }

            if (warnings.Count > 0)
            {
                sections.Add("响度回退：\n" + string.Join("\n", warnings));
            }

            var title = fatalError is not null
                ? "无法开始"
                : failures.Count > 0
                    ? "部分文件未入队"
                    : warnings.Count > 0
                        ? "响度分析已回退"
                        : "输出目录已回退";
            var severity = failures.Count > 0 ? InfoBarSeverity.Error : InfoBarSeverity.Warning;
            ShowError(severity, title, string.Join("\n\n", sections));
        }

        StatusMessage = queued > 0
            ? $"已入队 {queued} 个音频任务。"
            : "没有任务入队。";
    }

    private void OnFilesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        filesVersion++;

        if (e.OldItems is not null)
        {
            foreach (var row in e.OldItems.OfType<MediaFileRowViewModel>())
            {
                mediaInfos.Remove(row.FullPath);
                enqueuedRows.Remove(row);
            }
        }

        if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
        {
            mediaInfos.Clear();
            jobRows.Clear();
            enqueuedRows.Clear();
            cachedSourceRoot = null;
            cachedSourcePaths = [];
            cachedSourceVersion = -1;
        }

        if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add && e.NewItems is not null)
        {
            foreach (var item in e.NewItems)
            {
                if (item is MediaFileRowViewModel row)
                {
                    _ = ProbeAsync(row);
                }
            }
        }

        resetStructureDefault = true;
        EnqueueCommand.NotifyCanExecuteChanged();
        ScheduleRefresh();
    }

    private Task ProbeAsync(MediaFileRowViewModel row) =>
        ProbeRowAsync(row, mediaProbe, ApplyProbe, exception =>
        {
            row.DurationText = "—";
            row.CodecText = "探测失败";
            row.StatusText = DescribeSourcePath(row) + " · 探测失败";
            StatusMessage = $"无法探测 {row.FileName}：{exception.Message}";
        });

    private void ApplyProbe(MediaFileRowViewModel row, MediaInfo info)
    {
        mediaInfos[row.FullPath] = info;
        row.DurationText = FormatDuration(info.Duration);

        var audio = info.Streams?.FirstOrDefault(stream => stream.Kind == MediaStreamKind.Audio);
        if (audio is null)
        {
            row.CodecText = "无音轨";
            row.StatusText = DescribeSourcePath(row) + " · 无音轨";
            StatusMessage = $"{row.FileName} 中未找到音频流。";
        }
        else
        {
            row.CodecText = FormatAudioStream(audio);
            row.StatusText = DescribeSourcePath(row);
        }

        ScheduleRefresh();
    }

    private void OnJobProgressChanged(object? sender, JobProgress progress)
    {
        dispatcher.TryEnqueue(() => ApplyJobProgress(progress));
    }

    private void ApplyJobProgress(JobProgress progress)
    {
        if (!jobRows.TryGetValue(progress.JobId, out var row))
        {
            return;
        }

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

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (refreshing || e.PropertyName == nameof(CommandPreview))
        {
            return;
        }

        QuickPresets.RefreshSelection();
        if (e.PropertyName == nameof(IsBusy))
        {
            QuickPresets.IsEnabled = !IsBusy;
            EnqueueCommand.NotifyCanExecuteChanged();
            return;
        }

        ScheduleRefresh();
    }

    private void ScheduleRefresh()
    {
        if (!dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(ScheduleRefresh);
            return;
        }

        if (!refreshTimer.IsRunning)
        {
            refreshTimer.Start();
        }
    }

    private void OnRefreshTimerTick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        RefreshDerivedState();
    }

    /// <summary>
    /// Rebuilds the source-root cache once and refreshes the mirror state, row labels and preview.
    /// Collection and probe bursts are coalesced by <see cref="refreshTimer"/>, so a bulk import does
    /// not re-analyse the whole file list per added file.
    /// </summary>
    private void RefreshDerivedState()
    {
        if (refreshing)
        {
            return;
        }

        refreshing = true;
        try
        {
            EnsureSourceCache();
            var resetDefault = resetStructureDefault;
            resetStructureDefault = false;
            UpdateSourceStructurePlan(resetDefault);
            UpdateRowSourceLabels();
            UpdateCommandPreview();
            if (outputDirectoryWarning is { } warning)
            {
                StatusMessage = warning;
            }
        }
        catch (Exception exception)
        {
            // A timer tick has no caller to catch an exception; report it instead of crashing the page.
            StatusMessage = "刷新参数失败：" + exception.Message;
        }
        finally
        {
            refreshing = false;
        }
    }

    private void EnsureSourceCache()
    {
        if (cachedSourceVersion == filesVersion)
        {
            return;
        }

        cachedSourcePaths = Files.Select(file => file.FullPath).ToList();
        cachedSourceRoot = SourceTreeMirror.AnalyzeSources(cachedSourcePaths);
        cachedSourceVersion = filesVersion;
    }

    private void UpdateRowSourceLabels()
    {
        foreach (var row in Files)
        {
            if (enqueuedRows.Contains(row))
            {
                continue;
            }

            var suffix = row.CodecText switch
            {
                "探测失败" => " · 探测失败",
                "无音轨" => " · 无音轨",
                _ => string.Empty,
            };
            row.StatusText = DescribeSourcePath(row) + suffix;
        }
    }

    private void UpdateCommandPreview()
    {
        try
        {
            var row = Files.FirstOrDefault();
            if (row is null)
            {
                CommandPreview = "添加文件后在这里预览 ffmpeg 命令。";
                return;
            }

            var settings = CreateSettings();
            var outputPath = GetOutputPlan(row.FullPath, out var planWarning).BuildOutputPath(
                row.FullPath,
                Path.GetFileNameWithoutExtension(row.FullPath),
                AudioFormatCatalog.GetExtension(settings.Format));
            var duration = ProbeDuration(row.FullPath);
            var builder = new AudioJobBuilder();
            var plan = ExtractAudio
                ? builder.BuildExtractAudio(
                    row.FullPath,
                    outputPath,
                    settings,
                    (int)Math.Round(AudioStreamIndex),
                    analysis: null,
                    sourceDuration: duration)
                : builder.BuildConversion(
                    row.FullPath,
                    outputPath,
                    settings,
                    analysis: null,
                    sourceDuration: duration);

            var preview = "ffmpeg " + string.Join(" ", plan.Arguments.Select(QuoteArgument));
            if (settings.Loudness.Mode == AudioLoudnessMode.EbuR128
                && settings.Loudness.Pass == AudioLoudnessPass.TwoPass)
            {
                preview += "\n# 预览为分析前的命令；入队时会先分析输入，并在 loudnorm 后补全 measured_I/measured_TP/measured_LRA/measured_thresh/offset 与 linear=true。";
            }
            else if (settings.Loudness.Mode == AudioLoudnessMode.Peak)
            {
                preview += "\n# 预览为分析前的命令；入队时会先分析输入峰值，并在 -af 中插入 volume=<gain>dB。";
            }

            if (planWarning is { } directoryWarning)
            {
                preview += "\n# " + directoryWarning;
            }

            CommandPreview = preview;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            CommandPreview = "参数无效：" + exception.Message;
        }
    }

    private AudioSettings CreateSettings()
    {
        var trim = EnableTrim
            ? new AudioTrim(
                TimeSpan.FromSeconds(Math.Max(0, TrimStartSeconds)),
                TrimDurationSeconds > 0 ? TimeSpan.FromSeconds(TrimDurationSeconds) : null)
            : null;

        var bands = new List<AudioEqualizerBand>();
        if (EnableEqualizer)
        {
            if (Math.Abs(LowEqGainDb) >= 0.01)
            {
                bands.Add(new AudioEqualizerBand(100, LowEqGainDb));
            }

            if (Math.Abs(HighEqGainDb) >= 0.01)
            {
                bands.Add(new AudioEqualizerBand(10000, HighEqGainDb));
            }
        }

        var processing = new AudioProcessingSettings
        {
            Denoise = EnableDenoise,
            HighPassHz = EnableHighPass ? (int)Math.Round(HighPassHz) : null,
            LowPassHz = EnableLowPass ? (int)Math.Round(LowPassHz) : null,
            EqualizerBands = bands,
            Compressor = EnableCompressor ? new AudioCompressorSettings() : null,
            Limiter = EnableLimiter,
            Tempo = EnableTempo ? Tempo : null,
            FadeIn = EnableFadeIn ? TimeSpan.FromSeconds(FadeInSeconds) : null,
            FadeOut = EnableFadeOut ? TimeSpan.FromSeconds(FadeOutSeconds) : null,
        };

        var loudness = new AudioLoudnessSettings
        {
            Mode = SelectedLoudness.Mode,
            Pass = SelectedLoudness.Pass,
            TargetLoudnessLufs = TargetLufs,
            TruePeakDb = TruePeakDb,
        };

        var settings = new AudioSettings
        {
            Format = SelectedFormat.Format,
            BitrateMode = IsVbr && SupportsBitrate ? AudioBitrateMode.Variable : AudioBitrateMode.Constant,
            SampleRate = SelectedSampleRate.Value,
            Channels = SelectedChannels.Value,
            BitDepth = SelectedBitDepth.Value,
            Trim = trim,
            Processing = processing,
            Loudness = loudness,
        };

        // Hidden number boxes may contain an empty or unfinished edit from another format.
        if (UsesVbrQuality)
        {
            return settings with { VbrQuality = (int)Math.Round(VbrQuality) };
        }

        return BitrateEnabled ? settings with { BitrateKbps = (int)Math.Round(BitrateKbps) } : settings;
    }

    private TimeSpan? ProbeDuration(string path) =>
        mediaInfos.TryGetValue(path, out var info) ? info.Duration : null;

    private OutputDirectoryResolution ResolveFirstOutputDirectory()
    {
        var resolution = ResolveOutputDirectory(Files.FirstOrDefault()?.FullPath);
        outputDirectoryWarning = resolution.Warning;
        outputUsesSourceDirectory = IsSourceDirectoryResolution(resolution);
        return resolution;
    }

    /// <summary>
    /// Resolves the plan for one source file. In source-directory mode every file keeps its own
    /// folder; only a configured global/local directory shares one plan and mirrors the source tree.
    /// </summary>
    private SourceMirrorPlan GetOutputPlan(string sourcePath, out string? warning)
    {
        var resolution = ResolveOutputDirectory(sourcePath);
        warning = resolution.Warning;
        var outputDirectory = resolution.Directory;
        if (IsSourceDirectoryResolution(resolution))
        {
            return SourceMirrorPlan.Flat(outputDirectory);
        }

        EnsureSourceCache();
        var plan = SourceTreeMirror.Plan(outputDirectory, cachedSourcePaths, cachedSourceRoot!);
        return PreserveSourceStructure && plan.CanMirror
            ? plan
            : SourceMirrorPlan.Flat(outputDirectory);
    }

    private static bool IsSourceDirectoryResolution(OutputDirectoryResolution resolution) =>
        resolution.Source is OutputDirectorySource.SourceDirectory
            or OutputDirectorySource.FallbackSourceDirectory;

    private void UpdateSourceStructurePlan(bool resetDefault = false)
    {
        EnsureSourceCache();
        var resolution = ResolveFirstOutputDirectory();
        var outputDirectory = resolution.Directory;

        if (Files.Count > 0 && outputUsesSourceDirectory)
        {
            SourceStructureAvailable = false;
            PreserveSourceStructure = false;
            SourceStructureHint = "使用源文件目录：每个文件输出到各自所在文件夹。";
            return;
        }

        var plan = SourceTreeMirror.Plan(outputDirectory, cachedSourcePaths, cachedSourceRoot!);

        SourceStructureAvailable = plan.CanMirror && plan.HasNestedSources;
        if (!SourceStructureAvailable)
        {
            PreserveSourceStructure = false;
        }
        else if (resetDefault)
        {
            PreserveSourceStructure = true;
        }

        SourceStructureHint = plan.CanMirror
            ? plan.HasNestedSources
                ? $"输出目录：{plan.OutputDirectory}；镜像根：{plan.MirrorRoot}"
                : "所有文件在同一目录，输出为扁平结构。"
            : plan.DisabledReason ?? "无法保留目录结构。";
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => ScheduleRefresh();

    private string DescribeSourcePath(MediaFileRowViewModel row)
    {
        EnsureSourceCache();
        if (cachedSourceRoot?.Root is not { } root)
        {
            return row.FileName;
        }

        var relative = Path.GetRelativePath(root, Path.GetFullPath(row.FullPath));
        return relative == "." || Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal)
            ? row.FileName
            : relative;
    }

    private static string FormatAudioStream(MediaStreamInfo audio)
    {
        var parts = new List<string> { audio.CodecName };
        if (audio.SampleRate is { } sampleRate)
        {
            parts.Add($"{sampleRate / 1000d:0.#} kHz");
        }

        if (audio.Channels is { } channels)
        {
            parts.Add(channels == 6 ? "5.1" : $"{channels} ch");
        }

        return string.Join(" · ", parts);
    }

    private static string FormatDuration(TimeSpan? duration)
    {
        if (duration is not { } value)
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

    public void ShowError(InfoBarSeverity severity, string title, string message)
    {
        ErrorSeverity = severity;
        ErrorTitle = title;
        ErrorMessage = message;
        IsErrorOpen = true;
    }
}
