using System.Globalization;
using System.Text.RegularExpressions;

namespace FfMeowpeg.Core.Other;

/// <summary>
/// Builds <c>image2</c> argv for turning a numbered still sequence into a video, and derives the
/// printf pattern from a representative frame.
/// </summary>
public sealed partial class ImageSequenceJobBuilder
{
    public OtherJobPlan Build(string pattern, string outputPath, ImageSequenceSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        if (!PatternRegex().IsMatch(pattern))
        {
            throw new ArgumentException(
                $"Image sequence pattern '{pattern}' must contain a printf placeholder such as %04d.",
                nameof(pattern));
        }

        var builder = OtherArguments.CreateBase();
        builder.AddInput(pattern, input => input
            .Format("image2")
            .Option("-framerate", OtherArguments.Number(settings.FrameRate))
            .Option("-start_number", settings.StartNumber.ToString(CultureInfo.InvariantCulture)));
        builder.AddOutput(outputPath, output =>
        {
            output.VideoCodec(settings.VideoCodec);
            if (string.Equals(settings.VideoCodec, "libvpx-vp9", StringComparison.Ordinal))
            {
                // VP9 constant quality needs an unconstrained bitrate.
                output.VideoBitrate("0");
            }

            output.Crf(settings.Crf);
            output.PixelFormat(settings.PixelFormat);
            if (!string.IsNullOrWhiteSpace(settings.VideoFilter))
            {
                output.VideoFilter(settings.VideoFilter);
            }
        });

        return new OtherJobPlan(builder.Build(), outputPath);
    }

    /// <summary>
    /// Turns <c>shot_0042.png</c> into <c>shot_%04d.png</c> plus start number 42 (same directory).
    /// Fails when the file name has no trailing frame number, because image2 could not order such a folder.
    /// </summary>
    public static bool TryCreatePattern(string firstFramePath, out string pattern, out int startNumber)
    {
        pattern = string.Empty;
        startNumber = 0;
        if (string.IsNullOrWhiteSpace(firstFramePath))
        {
            return false;
        }

        var fileName = Path.GetFileName(firstFramePath);
        var extension = Path.GetExtension(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var match = FrameNumberRegex().Match(stem);
        if (!match.Success)
        {
            return false;
        }

        var digits = match.Groups["digits"].Value;
        if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out startNumber))
        {
            return false;
        }

        var placeholder = "%0" + digits.Length + "d";
        var candidate = match.Groups["prefix"].Value + placeholder + extension;
        var directory = Path.GetDirectoryName(firstFramePath);
        pattern = string.IsNullOrEmpty(directory) ? candidate : Path.Combine(directory, candidate);
        return true;
    }

    public static bool TryCreatePattern(string firstFramePath, out string pattern) =>
        TryCreatePattern(firstFramePath, out pattern, out _);

    [GeneratedRegex("%[0-9]*d", RegexOptions.CultureInvariant)]
    private static partial Regex PatternRegex();

    [GeneratedRegex("^(?<prefix>.*?)(?<digits>[0-9]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex FrameNumberRegex();
}
