using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Inspector;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FfMeowpeg.App.ViewModels.Pages.Inspector;

public sealed record InspectorKeyValue(string Label, string Value);

public sealed record InspectorStreamView(
    string Glyph,
    string Title,
    string Codec,
    string? Encoder,
    IReadOnlyList<InspectorKeyValue> Fields,
    IReadOnlyList<InspectorKeyValue> Metadata)
{
    public Visibility EncoderVisibility => Encoder is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility MetadataVisibility => Metadata.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public string MetadataTitle => $"轨道标签与附加数据（{Metadata.Count}）";
}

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

        FilePath = inspection.Path;
        Container = InspectorFormatting.DescribeContainer(inspection.Format);
        Metrics = BuildMetrics(inspection);
        OverviewItems = BuildOverview(inspection);
        var multipleVideos = inspection.VideoStreamCount > 1;
        Streams = inspection.Streams.Select(stream => BuildStream(stream, multipleVideos)).ToList();
        StreamSummary = string.Join("   ·   ", inspection.Streams
            .GroupBy(stream => stream.Kind)
            .Select(group => $"{InspectorFormatting.KindLabel(group.Key)} {group.Count()}"));
        Diagnostics = InspectionDisplay.HasNothingToInspect(inspection)
            ? string.Empty // Failed rows already show these messages in their error bar.
            : InspectionDisplay.DescribeDiagnostics(inspection);
        Chapters = inspection.Chapters
            .Select(chapter => new InspectorChapterView(
                string.IsNullOrWhiteSpace(chapter.Title) ? $"#{chapter.Id}" : $"#{chapter.Id} · {chapter.Title}",
                InspectorFormatting.FormatTimeRange(chapter.Start, chapter.End),
                InspectorFormatting.FormatTags(chapter.Tags)))
            .ToList();
        TagItems = BuildTags(inspection.Format.Tags);

        RawJson = inspection.RawJson;
        _ = BuildTreeAsync(inspection, dispatcher);
    }

    private CancellationTokenSource? coverLoad;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoverVisibility))]
    private BitmapImage? cover;

    public Visibility CoverVisibility => Cover is null ? Visibility.Collapsed : Visibility.Visible;

    // Only the expanded row requests artwork. Keep a successful thumbnail for re-expansion.
    internal async Task LoadCoverAsync(FileInspection inspection, AudioCoverReader reader)
    {
        if (Cover is not null || coverLoad is not null || AudioCoverReader.SelectStream(inspection) is null)
        {
            return;
        }

        using var request = new CancellationTokenSource();
        coverLoad = request;
        var token = request.Token;
        try
        {
            var png = await Task.Run(() => reader.ReadAsync(inspection, token), token);
            if (png is null || token.IsCancellationRequested)
            {
                return;
            }

            using var bytes = new MemoryStream(png, writable: false);
            using var stream = bytes.AsRandomAccessStream();
            var thumbnail = new BitmapImage();
            await thumbnail.SetSourceAsync(stream);
            if (!token.IsCancellationRequested)
            {
                Cover = thumbnail;
            }
        }
        catch (Exception)
        {
            // An unavailable or invalid cover must not hide the file's inspection results.
        }
        finally
        {
            if (ReferenceEquals(coverLoad, request))
            {
                coverLoad = null;
            }
        }
    }

    internal void CancelCoverLoad()
    {
        var request = coverLoad;
        coverLoad = null;
        request?.Cancel();
    }

    public string FilePath { get; }

    public string Container { get; }

    public string StreamSummary { get; }

    public string Diagnostics { get; }

    public Visibility DiagnosticsVisibility => ToVisibility(Diagnostics.Length);

    public IReadOnlyList<InspectorKeyValue> Metrics { get; }

    public IReadOnlyList<InspectorKeyValue> OverviewItems { get; }

    public IReadOnlyList<InspectorStreamView> Streams { get; }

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

    public Visibility StreamsVisibility => ToVisibility(Streams.Count);

    public Visibility ChaptersVisibility => ToVisibility(Chapters.Count);

    public Visibility TagsVisibility => ToVisibility(TagItems.Count);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopyStatusVisibility))]
    private string copyStatus = string.Empty;

    public Visibility CopyStatusVisibility => ToVisibility(CopyStatus.Length);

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

    private static InspectorStreamView BuildStream(InspectionStream stream, bool multipleVideos)
    {
        var glyph = stream.Kind switch
        {
            MediaStreamKind.Video => "\uE714",
            MediaStreamKind.Audio => "\uE8D6",
            MediaStreamKind.Image => "\uEB9F",
            MediaStreamKind.Subtitle => "\uE8D2",
            MediaStreamKind.Attachment => "\uE723",
            _ => "\uE8A5",
        };
        var codec = string.IsNullOrWhiteSpace(stream.CodecLongName)
            ? stream.CodecName
            : $"{stream.CodecName}（{stream.CodecLongName}）";
        var fields = new List<InspectorKeyValue>();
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
        Add(fields, "编码档次", stream.Profile);
        Add(fields, "编码级别", stream.Level?.ToString(CultureInfo.InvariantCulture));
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

        foreach (var (label, value) in InspectionDisplay.HdrFields(stream))
        {
            Add(fields, label, value);
        }

        Add(fields, "色彩范围", stream.ColorRange);
        Add(fields, "色彩空间", stream.ColorSpace);
        Add(fields, "传输特性", stream.ColorTransfer);
        Add(fields, "色彩原色", stream.ColorPrimaries);
        if (stream.DispositionFlags is { Count: > 0 } flags)
        {
            Add(fields, "轨道标记", InspectorFormatting.FormatDisposition(flags));
        }

        if (multipleVideos && stream.Kind == MediaStreamKind.Video)
        {
            fields.AddRange(BuildCaptureItems(CaptureMetadataReader.FromVideoTags(stream)));
        }

        var metadata = BuildTags(stream.Tags);
        if (stream.SideData is { Count: > 0 } sideData)
        {
            foreach (var item in sideData)
            {
                metadata.Add(new InspectorKeyValue("附加数据", InspectorFormatting.FormatSideData(item)));
            }
        }

        return new InspectorStreamView(
            glyph,
            $"{InspectorFormatting.KindLabel(stream.Kind)}  #{stream.Index}",
            codec,
            InspectionDisplay.EncoderForDisplay(stream),
            fields,
            metadata);
    }

    private static List<InspectorKeyValue> BuildTags(IReadOnlyDictionary<string, string>? tags) =>
        tags?.Select(tag => new InspectorKeyValue(tag.Key, tag.Value)).ToList() ?? [];

    private static IReadOnlyList<InspectorKeyValue> BuildCaptureItems(CaptureMetadata capture)
    {
        // Ordinary transcodes often have only an encoder tag. Omit absent camera settings.
        var items = new List<InspectorKeyValue>();
        Add(items, "设备厂商", capture.DeviceMake);
        Add(items, "设备型号", capture.DeviceModel);
        Add(items, "镜头", capture.Lens);
        Add(items, "ISO", capture.Iso);
        Add(items, "光圈", capture.Aperture);
        Add(items, "快门", capture.ShutterSpeed);
        Add(items, "曝光补偿", capture.ExposureBias);
        Add(items, "焦距", capture.FocalLength);
        Add(items, "拍摄或创建时间", capture.CapturedAt);
        Add(items, "拍摄地点", capture.Location);
        Add(items, "写入软件", capture.Software);
        Add(items, "文件编码与写入工具", capture.ContainerEncoder);
        Add(items, "文件来源（vendor）", capture.Vendor);
        Add(items, "流处理器", capture.Handler);
        return items;
    }

    private static IReadOnlyList<InspectorKeyValue> BuildMetrics(FileInspection inspection)
    {
        var metrics = new List<InspectorKeyValue>();
        if (inspection.IsStillImageFile)
        {
            var image = inspection.Streams.First(stream => stream.Kind == MediaStreamKind.Image);
            metrics.Add(new("分辨率", InspectorFormatting.FormatResolution(image.Width, image.Height)));
            metrics.Add(new("位深", InspectorFormatting.FormatBits(image.BitDepth)));
        }
        else
        {
            var duration = InspectorFormatting.ResolveDuration(inspection);
            metrics.Add(new("时长", InspectorFormatting.FormatDurationPrecise(duration)));
            metrics.Add(new("总码率", InspectorFormatting.FormatBitRate(InspectionDisplay.BitRateForDisplay(inspection))));
        }

        metrics.Add(new("文件大小", InspectorFormatting.FormatSize(inspection.Format.SizeBytes)));
        metrics.Add(new("轨道数量", $"{inspection.Format.StreamCount} 条"));
        return metrics;
    }

    private static IReadOnlyList<InspectorKeyValue> BuildOverview(FileInspection inspection)
    {
        var format = inspection.Format;
        var items = new List<InspectorKeyValue> { new("章节", $"{inspection.ChapterCount} 个") };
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
