namespace FfMeowpeg.Core.Other;

/// <summary>
/// Builds stream-copy remux argv. Every stream is copied with <c>-c copy</c>; streams are mapped
/// explicitly instead of with <c>-map 0</c> so container-only tracks such as QuickTime <c>tmcd</c>
/// data streams never reach the output muxer (the Sony MP4 failure case).
/// </summary>
public sealed class RemuxJobBuilder
{
    public OtherJobPlan Build(string inputPath, string outputPath, RemuxSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        if (settings.FastStart && !RemuxContainerCatalog.SupportsFastStart(outputPath))
        {
            throw new ArgumentException(
                "faststart is only valid for MP4 and MOV output.",
                nameof(settings));
        }

        if (settings.StreamIndexes is null
            && settings.KeepSubtitles
            && RemuxContainerCatalog.IsMp4Family(outputPath))
        {
            throw new ArgumentException(
                "MP4/MOV cannot store text subtitle streams copied with -c copy; clear subtitle "
                + "retention or choose MKV.",
                nameof(settings));
        }

        var builder = OtherArguments.CreateBase();
        builder.AddInput(inputPath);
        builder.AddOutput(outputPath, output =>
        {
            if (settings.StreamIndexes is { } indexes)
            {
                foreach (var index in indexes)
                {
                    output.Map($"0:{index}");
                }
            }
            else
            {
                OtherArguments.AddTypeMaps(output, settings.KeepVideo, settings.KeepAudio, settings.KeepSubtitles);
            }

            output.Option("-c", "copy");
            output.Option("-map_metadata", settings.PreserveMetadata ? "0" : "-1");
            output.Option("-map_chapters", settings.PreserveChapters ? "0" : "-1");
            if (settings.FastStart)
            {
                output.MovFlags("+faststart");
            }
        });

        return new OtherJobPlan(builder.Build(), outputPath);
    }
}
