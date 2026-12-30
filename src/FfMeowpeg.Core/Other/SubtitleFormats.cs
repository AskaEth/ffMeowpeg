namespace FfMeowpeg.Core.Other;

public enum SubtitleFormat
{
    SubRip,
    Ass,
    WebVtt
}

public static class SubtitleFormatCatalog
{
    public static IReadOnlyList<SubtitleFormat> All { get; } =
    [
        SubtitleFormat.SubRip,
        SubtitleFormat.Ass,
        SubtitleFormat.WebVtt,
    ];

    public static string GetExtension(SubtitleFormat format) => format switch
    {
        SubtitleFormat.SubRip => ".srt",
        SubtitleFormat.Ass => ".ass",
        SubtitleFormat.WebVtt => ".vtt",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown subtitle format."),
    };

    /// <summary>The ffmpeg subtitle encoder that writes <paramref name="format"/>.</summary>
    public static string GetCodec(SubtitleFormat format) => format switch
    {
        SubtitleFormat.SubRip => "srt",
        SubtitleFormat.Ass => "ass",
        SubtitleFormat.WebVtt => "webvtt",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown subtitle format."),
    };

    public static string GetDisplayName(SubtitleFormat format) => format switch
    {
        SubtitleFormat.SubRip => "SubRip (SRT)",
        SubtitleFormat.Ass => "ASS / SSA",
        SubtitleFormat.WebVtt => "WebVTT",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown subtitle format."),
    };

    /// <summary>Matroska cannot carry a WebVTT stream, so merging is limited to text formats.</summary>
    public static bool CanMergeIntoContainer(SubtitleFormat format) =>
        format is SubtitleFormat.SubRip or SubtitleFormat.Ass;

    public static bool TryGetFormat(string pathOrExtension, out SubtitleFormat format)
    {
        var value = pathOrExtension?.Trim() ?? string.Empty;
        var lastDot = value.LastIndexOf('.');
        var lastSeparator = Math.Max(value.LastIndexOf('/'), value.LastIndexOf('\\'));
        var extension = lastDot > lastSeparator && lastDot >= 0 ? value[lastDot..] : string.Empty;

        switch (extension.ToLowerInvariant())
        {
            case ".srt":
                format = SubtitleFormat.SubRip;
                return true;
            case ".ass":
            case ".ssa":
                format = SubtitleFormat.Ass;
                return true;
            case ".vtt":
            case ".webvtt":
                format = SubtitleFormat.WebVtt;
                return true;
            default:
                format = default;
                return false;
        }
    }

    public static bool IsSubtitleFile(string path) => TryGetFormat(path, out _);
}
