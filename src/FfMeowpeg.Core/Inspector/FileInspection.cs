using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Inspector;

/// <summary>Container-level fields extracted from <c>ffprobe -show_format</c>.</summary>
public sealed record InspectionFormat(
    string? FormatName,
    string? FormatLongName,
    TimeSpan? StartTime,
    TimeSpan? Duration,
    long? SizeBytes,
    long? BitRate,
    int? ProbeScore,
    int StreamCount,
    int ProgramCount,
    IReadOnlyDictionary<string, string>? Tags);

/// <summary>Key/value entry of an ffprobe <c>side_data_list</c> item.</summary>
public sealed record InspectionSideData(
    string Type,
    IReadOnlyDictionary<string, string> Properties);

/// <summary>
/// One ffprobe stream with the fields the inspector shows. Anything not extracted here stays
/// available through <see cref="FileInspection.RawJson"/> and <see cref="FileInspection.BuildJsonTree"/>.
/// </summary>
public sealed record InspectionStream(
    int Index,
    MediaStreamKind Kind,
    string CodecName,
    string? CodecLongName = null,
    string? Profile = null,
    int? Level = null,
    int? Width = null,
    int? Height = null,
    double? FrameRate = null,
    string? PixelFormat = null,
    int? BitDepth = null,
    string? ColorRange = null,
    string? ColorSpace = null,
    string? ColorTransfer = null,
    string? ColorPrimaries = null,
    string? HdrFormat = null,
    bool IsHdr = false,
    string? SampleFormat = null,
    int? SampleRate = null,
    int? Channels = null,
    string? ChannelLayout = null,
    long? BitRate = null,
    TimeSpan? Duration = null,
    string? Language = null,
    int? Rotation = null,
    IReadOnlyList<string>? DispositionFlags = null,
    IReadOnlyList<InspectionSideData>? SideData = null,
    IReadOnlyDictionary<string, string>? Tags = null);

public sealed record InspectionChapter(
    int Id,
    TimeSpan? Start,
    TimeSpan? End,
    string? Title,
    IReadOnlyDictionary<string, string>? Tags);

public sealed record InspectionProgram(
    int ProgramId,
    int ProgramNumber,
    string? Name,
    IReadOnlyList<int> StreamIndexes,
    IReadOnlyDictionary<string, string>? Tags);

/// <summary>
/// Everything the inspector page needs for one file. The JSON tree is not materialized here: call
/// <see cref="BuildJsonTree"/> when the row is expanded so collapsed rows only retain the raw text.
/// </summary>
public sealed record FileInspection(
    string Path,
    string RawJson,
    InspectionFormat Format,
    IReadOnlyList<InspectionStream> Streams,
    IReadOnlyList<InspectionChapter> Chapters,
    IReadOnlyList<InspectionProgram> Programs,
    IReadOnlyList<string> Diagnostics)
{
    /// <summary>Time in the external process, including startup and reading its output.</summary>
    public TimeSpan? ProbeDuration { get; init; }

    public int VideoStreamCount => Streams.Count(stream => stream.Kind == MediaStreamKind.Video);

    public int ImageStreamCount => Streams.Count(stream => stream.Kind == MediaStreamKind.Image);

    public int AudioStreamCount => Streams.Count(stream => stream.Kind == MediaStreamKind.Audio);

    public int SubtitleStreamCount => Streams.Count(stream => stream.Kind == MediaStreamKind.Subtitle);

    public int ChapterCount => Chapters.Count;

    /// <summary>
    /// True for a file that holds only still images: no video, audio or subtitle stream to play. Such a
    /// file's container duration/bit rate describes the one-frame wrapper, not user-meaningful media, so
    /// the page hides both instead of showing e.g. <c>0.04 s</c> and <c>1.75 Mbps</c> for a JPEG.
    /// </summary>
    public bool IsStillImageFile =>
        ImageStreamCount > 0
        && VideoStreamCount == 0
        && AudioStreamCount == 0
        && SubtitleStreamCount == 0;

    public JsonTree BuildJsonTree(int treeNodeLimit = JsonTreeBuilder.DefaultNodeLimit) =>
        JsonTreeBuilder.BuildFromJson(RawJson, treeNodeLimit);
}
