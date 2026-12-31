using System.Globalization;

namespace FfMeowpeg.Core.Other;

public enum SnapshotFormat
{
    Png,
    Jpeg,
}

public sealed record SnapshotSettings(TimeSpan Position, SnapshotFormat Format = SnapshotFormat.Png, int? Width = null)
{
    public string Extension => Format switch
    {
        SnapshotFormat.Png => ".png",
        SnapshotFormat.Jpeg => ".jpg",
        _ => throw new ArgumentOutOfRangeException(nameof(Format)),
    };

    public string FileSuffix => FormattableString.Invariant(
        $"_frame_{(long)Position.TotalHours:00}-{Position.Minutes:00}-{Position.Seconds:00}.{Position.Milliseconds:000}");
}

/// <summary>Extracts a single frame from the first video stream other than cover art.</summary>
public sealed class SnapshotJobBuilder
{
    public OtherJobPlan Build(string inputPath, string outputPath, SnapshotSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Position < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Snapshot time cannot be negative.");
        }

        if (settings.Width is < 1 or > 16384)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Snapshot width must be between 1 and 16384.");
        }

        OtherArguments.EnsureExtension(outputPath, settings.Extension, nameof(outputPath));

        // An input with no known duration can seek past its last frame. Never report success
        // (or commit a stale temporary file) if FFmpeg wrote no packets.
        var builder = OtherArguments.CreateBase().AddOption("-abort_on", "empty_output");
        builder.AddInput(inputPath, input =>
        {
            if (settings.Position > TimeSpan.Zero)
            {
                input.Seek(settings.Position);
            }
        });
        builder.AddOutput(outputPath, output =>
        {
            output.Map("0:V:0").Option("-frames:v", "1");
            if (settings.Width is { } width)
            {
                output.VideoFilter($"scale={width.ToString(CultureInfo.InvariantCulture)}:-1:flags=lanczos");
            }

            if (settings.Format == SnapshotFormat.Jpeg)
            {
                output.VideoCodec("mjpeg").Option("-q:v", "2");
            }
            else
            {
                output.VideoCodec("png");
            }

            // A single literal file name even when the source stem contains % or digits.
            output.Format("image2").Option("-update", "1");
        });

        return new OtherJobPlan(builder.Build(), outputPath);
    }
}
