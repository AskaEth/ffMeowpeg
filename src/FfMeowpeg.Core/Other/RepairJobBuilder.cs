namespace FfMeowpeg.Core.Other;

/// <summary>Builds tolerant-decode argv for damaged files, with an optional timestamp rebuild.</summary>
public sealed class RepairJobBuilder
{
    public OtherJobPlan Build(string inputPath, string outputPath, RepairSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        var flags = new List<string>();
        if (settings.RebuildTimestamps)
        {
            flags.Add("genpts");
        }

        if (settings.DiscardCorrupt)
        {
            flags.Add("discardcorrupt");
        }

        var builder = OtherArguments.CreateBase();
        builder.AddInput(inputPath, input =>
        {
            if (flags.Count > 0)
            {
                input.Option("-fflags", "+" + string.Join("+", flags));
            }

            if (settings.DiscardCorrupt)
            {
                input.Option("-err_detect", "ignore_err");
            }
        });

        builder.AddOutput(outputPath, output =>
        {
            OtherArguments.AddTypeMaps(output, video: true, audio: true, subtitle: true);
            if (settings.Mode == RepairMode.Remux)
            {
                output.Option("-c", "copy");
            }
            else
            {
                output.VideoCodec(settings.VideoCodec);
                output.Crf(settings.Crf);
                output.AudioCodec(settings.AudioCodec);
                output.SubtitleCodec("copy");
            }
        });

        return new OtherJobPlan(builder.Build(), outputPath);
    }
}
