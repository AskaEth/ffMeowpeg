namespace FfMeowpeg.Core.Other;

/// <summary>Builds the remux argv that rewrites global metadata with <c>-metadata key=value</c>.</summary>
public sealed class MetadataJobBuilder
{
    public OtherJobPlan Build(string inputPath, string outputPath, MetadataEditSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        var builder = OtherArguments.CreateBase();
        builder.AddInput(inputPath);
        builder.AddOutput(outputPath, output =>
        {
            OtherArguments.AddTypeMaps(output, video: true, audio: true, subtitle: true);
            output.Option("-c", "copy");
            output.Option("-map_metadata", settings.ClearExisting ? "-1" : "0");
            output.Option("-map_chapters", settings.PreserveChapters ? "0" : "-1");
            foreach (var entry in settings.Entries)
            {
                output.Metadata(entry.Key, entry.Value);
            }
        });

        return new OtherJobPlan(builder.Build(), outputPath);
    }
}
