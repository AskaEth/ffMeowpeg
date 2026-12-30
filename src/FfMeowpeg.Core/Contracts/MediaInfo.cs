namespace FfMeowpeg.Core.Contracts;

public sealed record MediaInfo(
    string Path,
    string FormatName,
    string? FormatLongName = null,
    TimeSpan? Duration = null,
    long? SizeBytes = null,
    long? BitRate = null,
    IReadOnlyList<MediaStreamInfo>? Streams = null,
    IReadOnlyDictionary<string, string>? Tags = null);
