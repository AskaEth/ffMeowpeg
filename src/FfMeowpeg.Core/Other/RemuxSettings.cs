namespace FfMeowpeg.Core.Other;

public sealed record RemuxContainer(string Extension, string DisplayName, bool SupportsFastStart);

public static class RemuxContainerCatalog
{
    public static IReadOnlyList<RemuxContainer> All { get; } =
    [
        new(".mkv", "Matroska (MKV)", false),
        new(".mp4", "MP4", true),
        new(".mov", "QuickTime (MOV)", true),
        new(".ts", "MPEG-TS", false),
        new(".webm", "WebM", false),
    ];

    public static bool SupportsFastStart(string outputPath)
    {
        var extension = Path.GetExtension(outputPath);
        return All.Any(container =>
            container.SupportsFastStart
            && string.Equals(container.Extension, extension, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// MP4/MOV cannot store the text subtitle codecs (subrip/ass/webvtt) that <c>-c copy</c> would
    /// carry, so a subtitle stream mapped into these containers fails at mux time.
    /// </summary>
    public static bool IsMp4Family(string outputPath) =>
        Path.GetExtension(outputPath).ToLowerInvariant() is ".mp4" or ".mov" or ".m4v";
}

/// <summary>
/// Track selection and container flags for a stream-copy remux. <see cref="StreamIndexes"/> wins over
/// the per-kind switches when it is set; mapping by absolute index is how a user drops one specific
/// track without dropping its whole kind.
/// </summary>
public sealed record RemuxSettings
{
    public bool KeepVideo { get; init; } = true;

    public bool KeepAudio { get; init; } = true;

    public bool KeepSubtitles { get; init; } = true;

    /// <summary>Absolute stream indexes to map. <c>null</c> maps every stream of the enabled kinds.</summary>
    public IReadOnlyList<int>? StreamIndexes { get; init; }

    public bool PreserveMetadata { get; init; } = true;

    public bool PreserveChapters { get; init; } = true;

    public bool FastStart { get; init; }

    public void Validate()
    {
        if (StreamIndexes is null)
        {
            if (!KeepVideo && !KeepAudio && !KeepSubtitles)
            {
                throw new ArgumentException("A remux must keep at least one stream kind.");
            }

            return;
        }

        if (StreamIndexes.Count == 0)
        {
            throw new ArgumentException("Select at least one stream index.");
        }

        var seen = new HashSet<int>();
        foreach (var index in StreamIndexes)
        {
            if (index < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(StreamIndexes), index, "Stream index must not be negative.");
            }

            if (!seen.Add(index))
            {
                throw new ArgumentException($"Stream index {index} is selected twice.", nameof(StreamIndexes));
            }
        }
    }
}
