using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Inspector;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace FfMeowpeg.App.ViewModels.Pages.Inspector;

public sealed record InspectorKeyValue(string Label, string Value);

public sealed record InspectorStreamView(string Title, IReadOnlyList<InspectorKeyValue> Fields);

public sealed record InspectorChapterView(string Title, string TimeRange, string Tags)
{
    public Visibility TagsVisibility =>
        string.IsNullOrEmpty(Tags) ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>
/// Details of one inspected file. The page creates this only when a row is expanded; the JSON tree
/// is built in the background then, and the raw JSON text is only copied into the TextBox when its
/// inner Expander opens.
/// </summary>
public sealed partial class InspectionDetailViewModel : ObservableObject
{
    public InspectionDetailViewModel(FileInspection inspection, DispatcherQueue dispatcher)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        ArgumentNullException.ThrowIfNull(dispatcher);

        OverviewItems = BuildOverview(inspection);
        VideoStreams = BuildStreams(
            inspection,
            stream => stream.Kind is MediaStreamKind.Video or MediaStreamKind.Image);
        AudioStreams = BuildStreams(inspection, stream => stream.Kind == MediaStreamKind.Audio);
        OtherStreams = BuildStreams(
            inspection,
            stream => stream.Kind is MediaStreamKind.Subtitle
                or MediaStreamKind.Data
                or MediaStreamKind.Attachment
                or MediaStreamKind.Unknown);
        Chapters = inspection.Chapters
            .Select(chapter => new InspectorChapterView(
                string.IsNullOrWhiteSpace(chapter.Title) ? $"#{chapter.Id}" : $"#{chapter.Id} · {chapter.Title}",
                InspectorFormatting.FormatTimeRange(chapter.Start, chapter.End),
                InspectorFormatting.FormatTags(chapter.Tags)))
            .ToList();
        TagItems = inspection.Format.Tags is { Count: > 0 } tags
            ? tags.Select(tag => new InspectorKeyValue(tag.Key, InspectorFormatting.Sanitize(tag.Value))).ToList()
            : [];

        RawJson = inspection.RawJson;
        _ = BuildTreeAsync(inspection, dispatcher);
    }

    public IReadOnlyList<InspectorKeyValue> OverviewItems { get; }

    public IReadOnlyList<InspectorStreamView> VideoStreams { get; }

    public IReadOnlyList<InspectorStreamView> AudioStreams { get; }

    public IReadOnlyList<InspectorStreamView> OtherStreams { get; }

    public IReadOnlyList<InspectorChapterView> Chapters { get; }

    public IReadOnlyList<InspectorKeyValue> TagItems { get; }

    public string RawJson { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CaptureVisibility))]
    private IReadOnlyList<InspectorKeyValue> captureItems = [];

    public Visibility CaptureVisibility =>
        CaptureItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    [ObservableProperty]
    private string rawJsonText = string.Empty;

    [ObservableProperty]
    private bool isRawJsonExpanded;

    [ObservableProperty]
    private IReadOnlyList<JsonTreeNode> jsonTreeRoots = [];

    [ObservableProperty]
    private string treeSummary = "正在构建 JSON 树…";

    [ObservableProperty]
    private bool isTreeTruncated;

    [ObservableProperty]
    private string treeTruncationMessage = string.Empty;

    [ObservableProperty]
    private bool isTreeLoading = true;

    public Visibility TreeLoadingVisibility => IsTreeLoading ? Visibility.Visible : Visibility.Collapsed;

    public Visibility TreeViewVisibility => IsTreeLoading ? Visibility.Collapsed : Visibility.Visible;

    public Visibility VideoVisibility => ToVisibility(VideoStreams.Count);

    public Visibility AudioVisibility => ToVisibility(AudioStreams.Count);

    public Visibility OtherVisibility => ToVisibility(OtherStreams.Count);

    public Visibility ChaptersVisibility => ToVisibility(Chapters.Count);

    public Visibility TagsVisibility => ToVisibility(TagItems.Count);

    [ObservableProperty]
    private string copyStatus = string.Empty;

    partial void OnIsTreeLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(TreeLoadingVisibility));
        OnPropertyChanged(nameof(TreeViewVisibility));
    }

    partial void OnIsRawJsonExpandedChanged(bool value)
    {
        if (value && string.IsNullOrEmpty(RawJsonText))
        {
            RawJsonText = RawJson;
        }
    }

    private async Task BuildTreeAsync(FileInspection inspection, DispatcherQueue dispatcher)
    {
        IReadOnlyList<InspectorKeyValue> captureItems;
        try
        {
            captureItems = await Task
                .Run(() => BuildCaptureItems(CaptureMetadataReader.Read(inspection)))
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The JSON tree is still useful when capture metadata cannot be read.
            captureItems = [];
        }

        dispatcher.TryEnqueue(() => CaptureItems = captureItems);

        try
        {
            var tree = await Task.Run(() => inspection.BuildJsonTree()).ConfigureAwait(false);
            dispatcher.TryEnqueue(() =>
            {
                JsonTreeRoots = [tree.Root];
                TreeSummary = $"JSON 树：{tree.NodeCount} 个节点（上限 {tree.NodeLimit}）";
                IsTreeTruncated = tree.IsTruncated;
                TreeTruncationMessage =
                    $"JSON 树超过 {tree.NodeLimit} 个节点，已截断；完整内容请展开下方原始 JSON 文本。";
                IsTreeLoading = false;
            });
        }
        catch (Exception exception)
        {
            dispatcher.TryEnqueue(() =>
            {
                TreeSummary = $"JSON 树构建失败：{exception.Message}";
                IsTreeLoading = false;
            });
        }
    }

    private static IReadOnlyList<InspectorStreamView> BuildStreams(
        FileInspection inspection,
        Func<InspectionStream, bool> predicate) =>
        inspection.Streams.Where(predicate).Select(BuildStream).ToList();

    private static InspectorStreamView BuildStream(InspectionStream stream)
    {
        var fields = new List<InspectorKeyValue>();
        Add(fields, "类型", InspectorFormatting.KindLabel(stream.Kind));
        Add(
            fields,
            "编码",
            string.IsNullOrWhiteSpace(stream.CodecLongName)
                ? stream.CodecName
                : $"{stream.CodecName}（{stream.CodecLongName}）");
        Add(fields, "Profile", stream.Profile);
        Add(fields, "Level", stream.Level?.ToString(CultureInfo.InvariantCulture));
        if (stream.Width is > 0 && stream.Height is > 0)
        {
            Add(fields, "分辨率", InspectorFormatting.FormatResolution(stream.Width, stream.Height));
        }

        if (InspectionDisplay.ShowsFrameRate(stream))
        {
            Add(fields, "帧率", InspectorFormatting.FormatFrameRate(stream.FrameRate));
        }

        if (stream.BitDepth is > 0)
        {
            Add(fields, "位深", InspectorFormatting.FormatBits(stream.BitDepth));
        }

        Add(fields, "像素格式", stream.PixelFormat);
        Add(fields, "采样格式", stream.SampleFormat);
        if (stream.SampleRate is > 0)
        {
            Add(fields, "采样率", InspectorFormatting.FormatSampleRate(stream.SampleRate));
        }

        if (stream.Channels is > 0)
        {
            Add(fields, "声道", InspectorFormatting.FormatChannels(stream.Channels, stream.ChannelLayout));
        }

        if (InspectionDisplay.ShowsBitRate(stream))
        {
            Add(fields, "码率", InspectorFormatting.FormatBitRate(stream.BitRate));
        }

        if (stream.Duration is { } duration
            && duration > TimeSpan.Zero
            && stream.Kind != MediaStreamKind.Image)
        {
            Add(fields, "时长", InspectorFormatting.FormatDurationPrecise(duration));
        }

        Add(
            fields,
            "语言",
            string.IsNullOrWhiteSpace(stream.Language)
                ? null
                : InspectorFormatting.LanguageLabel(stream.Language));
        if (stream.Rotation is { } rotation && rotation != 0)
        {
            Add(fields, "旋转", $"{rotation}°");
        }

        Add(fields, "HDR", stream.HdrFormat);
        Add(fields, "色彩范围", stream.ColorRange);
        Add(fields, "色彩空间", stream.ColorSpace);
        Add(fields, "传输特性", stream.ColorTransfer);
        Add(fields, "色彩原色", stream.ColorPrimaries);
        if (stream.DispositionFlags is { Count: > 0 } flags)
        {
            Add(fields, "Disposition", InspectorFormatting.FormatDisposition(flags));
        }

        if (stream.SideData is { Count: > 0 } sideData)
        {
            foreach (var item in sideData)
            {
                Add(fields, "Side data", InspectorFormatting.FormatSideData(item));
            }
        }

        var tags = InspectorFormatting.FormatTags(stream.Tags);
        if (tags.Length > 0)
        {
            Add(fields, "标签", tags);
        }

        return new InspectorStreamView(
            $"#{stream.Index} · {InspectorFormatting.KindLabel(stream.Kind)} · {stream.CodecName}",
            fields);
    }

    private const string Unrecorded = "未记录";

    private static IReadOnlyList<InspectorKeyValue> BuildCaptureItems(CaptureMetadata capture)
    {
        if (capture.IsEmpty)
        {
            return [];
        }

        var items = new List<InspectorKeyValue>
        {
            new("设备厂商", OrUnrecorded(capture.DeviceMake)),
            new("设备型号", OrUnrecorded(capture.DeviceModel)),
            new("镜头", OrUnrecorded(capture.Lens)),
            new("ISO", OrUnrecorded(capture.Iso)),
            new("光圈", OrUnrecorded(capture.Aperture)),
            new("快门", OrUnrecorded(capture.ShutterSpeed)),
        };

        if (!string.IsNullOrWhiteSpace(capture.ExposureBias))
        {
            items.Add(new InspectorKeyValue("曝光补偿", capture.ExposureBias));
        }

        items.Add(new InspectorKeyValue("焦距", OrUnrecorded(capture.FocalLength)));
        items.Add(new InspectorKeyValue("拍摄时间", OrUnrecorded(capture.CapturedAt)));

        if (!string.IsNullOrWhiteSpace(capture.Location))
        {
            items.Add(new InspectorKeyValue("拍摄地点", capture.Location));
        }

        items.Add(new InspectorKeyValue("写入软件", OrUnrecorded(capture.Software)));
        items.Add(new InspectorKeyValue("编码器（容器）", OrUnrecorded(capture.ContainerEncoder)));
        items.Add(new InspectorKeyValue("编码器（流）", OrUnrecorded(capture.StreamEncoder)));
        items.Add(new InspectorKeyValue("流处理器", OrUnrecorded(capture.Handler)));
        return items;
    }

    private static string OrUnrecorded(string? value) =>
        string.IsNullOrWhiteSpace(value) ? Unrecorded : value;

    private static IReadOnlyList<InspectorKeyValue> BuildOverview(FileInspection inspection)
    {
        var format = inspection.Format;
        var container = format.FormatLongName is { Length: > 0 } longName
            ? string.IsNullOrWhiteSpace(format.FormatName)
                ? longName
                : $"{longName}（{format.FormatName}）"
            : format.FormatName ?? string.Empty;

        var items = new List<InspectorKeyValue>
        {
            new("文件路径", inspection.Path),
            new("容器", string.IsNullOrWhiteSpace(container) ? "—" : container),
            new(
                "时长",
                InspectorFormatting.FormatDurationPrecise(InspectionDisplay.DurationForDisplay(inspection))),
            new("大小", InspectorFormatting.FormatSize(format.SizeBytes)),
            new(
                "总码率",
                InspectorFormatting.FormatBitRate(InspectionDisplay.BitRateForDisplay(inspection))),
            new("流数量", $"{format.StreamCount} 条（{InspectionDisplay.DescribeStreamCounts(inspection)}）"),
            new("章节", $"{inspection.ChapterCount} 个"),
        };

        if (format.StartTime is { } startTime)
        {
            items.Add(new InspectorKeyValue("起始时间", InspectorFormatting.FormatDurationPrecise(startTime)));
        }

        if (format.ProbeScore is { } score)
        {
            items.Add(new InspectorKeyValue("探测分数", score.ToString(CultureInfo.InvariantCulture)));
        }

        if (format.ProgramCount > 0)
        {
            items.Add(new InspectorKeyValue("节目", $"{format.ProgramCount} 个"));
        }

        foreach (var diagnostic in inspection.Diagnostics)
        {
            items.Add(new InspectorKeyValue("诊断", diagnostic));
        }

        return items;
    }

    private static void Add(List<InspectorKeyValue> fields, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            fields.Add(new InspectorKeyValue(label, value));
        }
    }

    private static Visibility ToVisibility(int count) =>
        count > 0 ? Visibility.Visible : Visibility.Collapsed;
}
