using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FfMeowpeg.App.ViewModels.Pages.Audio;
using FfMeowpeg.Core.Audio;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Other;
using FfMeowpeg.Core.Output;
using Microsoft.UI.Xaml;

namespace FfMeowpeg.App.ViewModels.Pages.Other;

public sealed record SnapshotFormatOption(SnapshotFormat Format, string Label);

public sealed partial class OtherPageViewModel
{
    private static readonly SnapshotFormatOption[] SnapshotFormats =
    [
        new(SnapshotFormat.Png, "PNG · 无损"),
        new(SnapshotFormat.Jpeg, "JPEG · 小体积"),
    ];

    private static readonly AudioFormatOption[] ConcatFormats =
    [
        new(AudioFormat.Mp3, "MP3 · 192 kbps"),
        new(AudioFormat.Aac, "AAC (M4A) · 192 kbps"),
        new(AudioFormat.Flac, "FLAC"),
        new(AudioFormat.Wav, "WAV · 16 bit"),
    ];

    // Track row instances so that a deleted file re-added while its old probe is still
    // running does not inherit the previous completion.
    private readonly HashSet<MediaFileRowViewModel> pendingToolProbes = [];

    public Visibility SnapshotPanelVisibility => PanelVisibility(OtherOperation.Snapshot);

    public Visibility AudioConcatPanelVisibility => PanelVisibility(OtherOperation.AudioConcat);

    public Visibility MirrorOptionVisibility =>
        SelectedOperation.Operation == OtherOperation.AudioConcat ? Visibility.Collapsed : Visibility.Visible;

    public IEnumerable<MediaFileRowViewModel>? ConcatRows =>
        SelectedOperation.Operation == OtherOperation.AudioConcat ? Files : null;

    public IReadOnlyList<SnapshotFormatOption> SnapshotFormatOptions => SnapshotFormats;

    public IReadOnlyList<AudioFormatOption> ConcatFormatOptions => ConcatFormats;

    [ObservableProperty]
    private SnapshotFormatOption selectedSnapshotFormat = SnapshotFormats[0];

    [ObservableProperty]
    private double snapshotSeconds;

    [ObservableProperty]
    private double snapshotWidth;

    [ObservableProperty]
    private AudioFormatOption selectedConcatFormat = ConcatFormats[0];

    private SnapshotSettings CreateSnapshotSettings()
    {
        if (!double.IsFinite(SnapshotSeconds) || SnapshotSeconds is < 0 or > 315360000)
        {
            throw new ArgumentException("请填写有效的非负截图时间。");
        }

        var width = double.IsNaN(SnapshotWidth) ? 0 : SnapshotWidth;
        if (width is < 0 or > 16384 || width != Math.Truncate(width))
        {
            throw new ArgumentException("截图宽度须为 0 至 16384 之间的整数。");
        }

        return new SnapshotSettings(
            TimeSpan.FromSeconds(SnapshotSeconds),
            SelectedSnapshotFormat?.Format ?? SnapshotFormat.Png,
            width == 0 ? null : (int)width);
    }

    private string? SnapshotIssue(MediaFileRowViewModel row)
    {
        if (!mediaInfos.TryGetValue(row.FullPath, out var info))
        {
            return "无法读取媒体信息";
        }

        var video = info.Streams?.FirstOrDefault(stream => stream.Kind == MediaStreamKind.Video);
        if (video is null)
        {
            return "未找到视频流";
        }

        var duration = video.Duration ?? info.Duration;
        return duration is { TotalSeconds: > 0 } length && SnapshotSeconds >= length.TotalSeconds
            ? "截图时间超出视频时长"
            : null;
    }

    private (string, string) SnapshotOutputSuffix()
    {
        var settings = CreateSnapshotSettings();
        return (settings.FileSuffix, settings.Extension);
    }

    private PlannedJob BuildSnapshotJob(MediaFileRowViewModel row)
    {
        var settings = CreateSnapshotSettings();
        var path = BuildOutputPath(row.FullPath, settings.FileSuffix, settings.Extension);
        var plan = new SnapshotJobBuilder().Build(row.FullPath, path, settings);
        return new PlannedJob(plan, [row], MediaKind.Image);
    }

    private AudioFormat ConcatFormat => SelectedConcatFormat?.Format ?? AudioFormat.Mp3;

    private string ConcatOutputPath(string first) =>
        BuildOutputPath(first, "_joined", AudioFormatCatalog.GetExtension(ConcatFormat));

    private PlannedJob BuildAudioConcatJob(IReadOnlyList<MediaFileRowViewModel> rows)
    {
        if (rows.Count < 2)
        {
            throw new ArgumentException("请至少添加两个包含音轨的文件。");
        }

        var path = ConcatOutputPath(rows[0].FullPath);
        var temporaryPath = OutputPlanner.GetTemporaryPath(path);
        TimeSpan? total = TimeSpan.Zero;
        foreach (var row in rows)
        {
            if (!mediaInfos.TryGetValue(row.FullPath, out var info))
            {
                throw new ArgumentException($"无法读取 {row.FileName}，请移除该文件后再拼接。");
            }

            var audio = info.Streams?.FirstOrDefault(stream => stream.Kind == MediaStreamKind.Audio);
            if (audio is null)
            {
                throw new ArgumentException($"{row.FileName} 没有音轨，请移除该文件后再拼接。");
            }

            if (string.Equals(path, row.FullPath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(temporaryPath, row.FullPath, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("拼接输出会与输入文件重名，请指定其他输出目录。");
            }

            var duration = audio.Duration ?? info.Duration;
            total = total is { } elapsed && duration is { Ticks: > 0 } length && length <= TimeSpan.MaxValue - elapsed
                ? elapsed + length
                : null;
        }

        var settings = new AudioSettings { Format = ConcatFormat, SampleRate = 48000, Channels = 2 };
        var inputs = rows.Select(row => row.FullPath).ToArray();
        var plan = new AudioJobBuilder().BuildConcat(inputs, path, settings);
        return new PlannedJob(new OtherJobPlan(plan.Arguments, plan.OutputPath), rows, MediaKind.Audio, total);
    }

    private bool CanMoveUp() => SelectedRow is { } row && Files.IndexOf(row) > 0;

    private bool CanMoveDown()
    {
        var index = SelectedRow is { } row ? Files.IndexOf(row) : -1;
        return index >= 0 && index < Files.Count - 1;
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveConcatUp() => MoveSelected(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveConcatDown() => MoveSelected(1);

    private void MoveSelected(int offset)
    {
        if (SelectedRow is not { } row || SelectedOperation.Operation != OtherOperation.AudioConcat)
        {
            return;
        }

        var index = Files.IndexOf(row);
        if (index >= 0 && index + offset >= 0 && index + offset < Files.Count)
        {
            Files.Move(index, index + offset);
            SelectedRow = row;
        }
    }

    private void NotifyConcatOrderChanged()
    {
        if (SelectedOperation.Operation == OtherOperation.AudioConcat)
        {
            MoveConcatUpCommand.NotifyCanExecuteChanged();
            MoveConcatDownCommand.NotifyCanExecuteChanged();
        }
    }
}
