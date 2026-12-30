using System.Globalization;

namespace FfMeowpeg.Core.Jobs;

internal readonly record struct ProgressSample(
    TimeSpan? Processed,
    double Speed,
    double FramesPerSecond,
    long? OutputSizeBytes);

/// <summary>
/// Accumulates the key=value lines emitted by <c>-progress pipe:1</c> and emits one sample per
/// <c>progress=</c> block. Unknown keys are ignored.
/// </summary>
internal sealed class FfmpegProgressParser
{
    private TimeSpan? _processed;
    private double _speed;
    private double _framesPerSecond;
    private long? _outputSizeBytes;

    public ProgressSample? Accept(string line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return null;
        }

        var separator = line.IndexOf('=');
        if (separator <= 0)
        {
            return null;
        }

        var key = line[..separator].Trim();
        var value = line[(separator + 1)..].Trim();

        switch (key)
        {
            case "out_time_us":
                if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var microseconds)
                    && microseconds >= 0)
                {
                    _processed = TimeSpan.FromTicks(microseconds * 10);
                }

                break;

            case "out_time":
                if (TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var time) && time >= TimeSpan.Zero)
                {
                    _processed = time;
                }

                break;

            case "speed":
                _speed = ParseSpeed(value);
                break;

            case "fps":
                _framesPerSecond = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var fps)
                    && fps > 0
                    ? fps
                    : 0;
                break;

            case "total_size":
                _outputSizeBytes = long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var size)
                    && size >= 0
                    ? size
                    : null;
                break;

            case "progress":
                return new ProgressSample(_processed, _speed, _framesPerSecond, _outputSizeBytes);
        }

        return null;
    }

    private static double ParseSpeed(string value)
    {
        var trimmed = value.TrimEnd('x', 'X');
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed) && speed > 0
            ? speed
            : 0;
    }
}
