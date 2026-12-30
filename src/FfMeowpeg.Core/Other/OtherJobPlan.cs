using System.Globalization;
using FfMeowpeg.Core.Execution;

namespace FfMeowpeg.Core.Other;

/// <summary>
/// The argv for one "other" job and the output path it was built for. The path is included as the
/// last argument so <see cref="Jobs.JobQueue"/> can swap in its temporary file.
/// </summary>
public sealed record OtherJobPlan(IReadOnlyList<string> Arguments, string OutputPath);

internal static class OtherArguments
{
    public static FfmpegArgumentsBuilder CreateBase() =>
        FfmpegArgumentsBuilder.Create()
            .HideBanner()
            .NoStdin()
            .OverwriteOutput()
            .WithProgress();

    public static string Seconds(TimeSpan value) => FfmpegArgumentsBuilder.FormatSeconds(value);

    public static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Maps every track of the enabled stream kinds; data and attachment streams stay out.</summary>
    public static void AddTypeMaps(FfmpegOutputOptions output, bool video, bool audio, bool subtitle)
    {
        if (video)
        {
            output.Map("0:v?");
        }

        if (audio)
        {
            output.Map("0:a?");
        }

        if (subtitle)
        {
            output.Map("0:s?");
        }
    }

    public static void EnsureExtension(string outputPath, string extension, string parameterName)
    {
        if (!string.Equals(Path.GetExtension(outputPath), extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Output path '{outputPath}' must use the {extension} extension.",
                parameterName);
        }
    }
}
