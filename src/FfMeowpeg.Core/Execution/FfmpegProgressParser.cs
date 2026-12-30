using System.Globalization;
using System.Text.RegularExpressions;

namespace FfMeowpeg.Core.Execution;

public sealed record FfmpegProgressSnapshot(
    bool IsFinal,
    TimeSpan? OutTime,
    double Speed,
    double FramesPerSecond,
    long? Frame,
    long? TotalSize);

/// <summary>
/// Consumes the key=value lines written by <c>-progress pipe:1</c> and emits one
/// normalized snapshot per block, i.e. when the trailing <c>progress=</c> line arrives.
/// </summary>
public sealed class FfmpegProgressParser
{
    private static readonly Regex KeyPattern = new(
        "^[a-z][a-z0-9_]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> KnownKeys = new(StringComparer.Ordinal)
    {
        "frame", "fps", "bitrate", "total_size",
        "out_time_us", "out_time_ms", "out_time",
        "dup_frames", "drop_frames", "speed", "progress",
    };

    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public FfmpegProgressSnapshot? Feed(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        var separator = line.IndexOf('=');
        if (separator <= 0)
        {
            return null;
        }

        var key = line[..separator].Trim();
        var value = line[(separator + 1)..].Trim();

        // The plain-text summary line ("frame=  59 fps=0.0 q=...") also contains '='
        // but its value has more of them; it is not a progress block.
        if (!KeyPattern.IsMatch(key) || value.Contains('=') || !KnownKeys.Contains(key))
        {
            return null;
        }

        _values[key] = value;
        return key == "progress" ? Emit() : null;
    }

    public FfmpegProgressSnapshot? Complete() => _values.Count == 0 ? null : Emit();

    public void Reset() => _values.Clear();

    private FfmpegProgressSnapshot? Emit()
    {
        var snapshot = new FfmpegProgressSnapshot(
            IsFinal: string.Equals(GetValue("progress"), "end", StringComparison.OrdinalIgnoreCase),
            OutTime: ParseOutTime(GetValue("out_time_us")),
            Speed: ParseSpeed(GetValue("speed")),
            FramesPerSecond: ParseDouble(GetValue("fps")) ?? 0,
            Frame: ParseLong(GetValue("frame")),
            TotalSize: ParseLong(GetValue("total_size")));

        _values.Clear();
        return snapshot;
    }

    private string? GetValue(string key) => _values.TryGetValue(key, out var value) ? value : null;

    private static TimeSpan? ParseOutTime(string? raw)
    {
        var microseconds = ParseLong(raw);
        if (microseconds is not { } value)
        {
            return null;
        }

        if (value < 0 || value > TimeSpan.MaxValue.Ticks / 10)
        {
            return null;
        }

        return TimeSpan.FromTicks(value * 10);
    }

    private static double ParseSpeed(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 0;
        }

        var trimmed = raw.TrimEnd('x', 'X').Trim();
        return ParseDouble(trimmed) ?? 0;
    }

    private static double? ParseDouble(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static long? ParseLong(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }
}
