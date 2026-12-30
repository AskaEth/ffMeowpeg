namespace FfMeowpeg.Core.Contracts;

public sealed record MediaStreamInfo(
    int Index,
    MediaStreamKind Kind,
    string CodecName,
    string? CodecLongName = null,
    string? Profile = null,
    int? Width = null,
    int? Height = null,
    double? FrameRate = null,
    int? BitDepth = null,
    string? PixelFormat = null,
    string? SampleFormat = null,
    int? SampleRate = null,
    int? Channels = null,
    string? ChannelLayout = null,
    TimeSpan? Duration = null,
    long? BitRate = null,
    string? Language = null,
    int? Rotation = null,
    ColorInfo? Color = null,
    IReadOnlyDictionary<string, string>? Tags = null);
