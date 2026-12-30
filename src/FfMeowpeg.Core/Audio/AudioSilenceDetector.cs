using System.Globalization;
using System.Text.RegularExpressions;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Diagnostics;
using FfMeowpeg.Core.Execution;
using FfMeowpeg.Core.Jobs;

namespace FfMeowpeg.Core.Audio;

public sealed record AudioSilenceOptions(double NoiseThresholdDb = -30, double MinimumSilenceSeconds = 1)
{
    public void Validate()
    {
        if (NoiseThresholdDb is < -100 or > 0)
        {
            throw new ArgumentOutOfRangeException(nameof(NoiseThresholdDb), NoiseThresholdDb, "Silence threshold must be between -100 and 0 dB.");
        }

        if (MinimumSilenceSeconds is <= 0 or > 600)
        {
            throw new ArgumentOutOfRangeException(nameof(MinimumSilenceSeconds), MinimumSilenceSeconds, "Minimum silence must be between 0 and 600 seconds.");
        }
    }
}

public sealed record AudioSilenceInterval(TimeSpan Start, TimeSpan? End);

public sealed record AudioSilenceAnalysis(IReadOnlyList<AudioSilenceInterval> Intervals, string? Error = null)
{
    public bool Succeeded => Error is null;

    /// <summary>
    /// Midpoint of every silence at least <paramref name="minimumSilence"/> long. A silence that runs to
    /// the end of the file uses the known <paramref name="totalDuration"/> when it is available.
    /// </summary>
    public IReadOnlyList<TimeSpan> ComputeSplitPoints(TimeSpan? totalDuration, TimeSpan minimumSilence)
    {
        if (minimumSilence <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumSilence), minimumSilence, "Minimum silence must be positive.");
        }

        var points = new List<TimeSpan>();
        foreach (var interval in Intervals.OrderBy(interval => interval.Start))
        {
            var end = interval.End ?? totalDuration;
            if (end is not { } effectiveEnd)
            {
                continue;
            }

            var length = effectiveEnd - interval.Start;
            if (length < minimumSilence)
            {
                continue;
            }

            var point = interval.Start + TimeSpan.FromTicks(length.Ticks / 2);
            if (point > TimeSpan.Zero && (points.Count == 0 || point > points[^1]))
            {
                points.Add(point);
            }
        }

        return points;
    }
}

/// <summary>
/// Detects silence with ffmpeg's <c>silencedetect</c> filter and derives split points from the
/// reported intervals.
/// </summary>
public sealed class AudioSilenceDetector
{
    private static readonly Regex StartRegex = new(
        @"silence_start:\s*(-?\d+(?:\.\d+)?)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex EndRegex = new(
        @"silence_end:\s*(-?\d+(?:\.\d+)?)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly IProcessRunner _runner;
    private readonly string _ffmpegPath;
    private readonly JobLogSink? _logSink;

    public AudioSilenceDetector(IProcessRunner runner, string ffmpegPath = "ffmpeg", JobLogSink? logSink = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpegPath);
        _ffmpegPath = ffmpegPath;
        _logSink = logSink;
    }

    public IReadOnlyList<string> BuildArguments(string inputPath, AudioSilenceOptions options, AudioTrim? trim = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        var builder = FfmpegArgumentsBuilder.Create().HideBanner().NoStdin();
        builder.AddInput(inputPath, input =>
        {
            if (trim is null)
            {
                return;
            }

            if (trim.Start > TimeSpan.Zero)
            {
                input.Seek(trim.Start);
            }

            if (trim.Duration is { } duration)
            {
                input.Duration(duration);
            }
        });

        var filter =
            "silencedetect="
            + $"noise={options.NoiseThresholdDb.ToString("0.###", CultureInfo.InvariantCulture)}dB"
            + $":d={options.MinimumSilenceSeconds.ToString("0.###", CultureInfo.InvariantCulture)}";
        builder.AddOption("-af", filter);
        builder.AddRawArguments("-f", "null", "-");
        return builder.Build();
    }

    public async Task<AudioSilenceAnalysis> AnalyzeAsync(
        string inputPath,
        AudioSilenceOptions options,
        AudioTrim? trim = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var request = new ProcessRunRequest(_ffmpegPath, BuildArguments(inputPath, options, trim));
            var startedAt = DateTimeOffset.UtcNow;
            var result = await _runner.RunAsync(request, progress: null, cancellationToken).ConfigureAwait(false);

            if (result.WasCanceled)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            if (!result.Succeeded)
            {
                return new AudioSilenceAnalysis([], DescribeFailure(result, request, inputPath, startedAt));
            }

            return Parse(result.StandardError);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new AudioSilenceAnalysis([], "silencedetect 失败：" + exception.Message);
        }
    }

    private string DescribeFailure(
        ProcessRunResult result,
        ProcessRunRequest request,
        string inputPath,
        DateTimeOffset startedAt)
    {
        var log = _logSink?.TryWrite(new JobLogContext
        {
            JobId = Guid.NewGuid(),
            InputPath = inputPath,
            Executable = request.FileName,
            Arguments = request.Arguments,
            WorkingDirectory = request.WorkingDirectory,
            ExitCode = result.ExitCode,
            StartedAt = startedAt,
            FinishedAt = DateTimeOffset.UtcNow,
            StandardOutput = result.StandardOutput,
            StandardError = result.StandardError,
        });

        if (log is null)
        {
            var detail = result.StandardError
                .Split('\n')
                .Select(line => line.Trim())
                .LastOrDefault(line => line.Length > 0);
            return detail is null
                ? $"silencedetect 失败：ffmpeg 退出码 {result.ExitCode}。"
                : "silencedetect 失败：" + (detail.Length > 200 ? detail[..200] : detail);
        }

        var info = FfmpegErrorTranslator.Default.Translate(result.ExitCode, result.StandardError);
        var suggestion = string.IsNullOrWhiteSpace(info.Suggestion) ? info.Explanation : info.Suggestion;
        var path = FfmpegFailureMessage.ShortenPath(log.Path, _logSink?.LocalAppDataRoot, 200);
        return $"silencedetect 失败：{info.Title}。{suggestion}；完整日志：{path}";
    }

    public static AudioSilenceAnalysis Parse(string standardError)
    {
        if (string.IsNullOrEmpty(standardError))
        {
            return new AudioSilenceAnalysis([]);
        }

        var intervals = new List<AudioSilenceInterval>();
        TimeSpan? pendingStart = null;
        foreach (var line in standardError.Split('\n'))
        {
            var startMatch = StartRegex.Match(line);
            if (startMatch.Success)
            {
                pendingStart = ParseSeconds(startMatch.Groups[1].Value);
                continue;
            }

            var endMatch = EndRegex.Match(line);
            if (endMatch.Success && pendingStart is { } start)
            {
                intervals.Add(new AudioSilenceInterval(start, ParseSeconds(endMatch.Groups[1].Value)));
                pendingStart = null;
            }
        }

        if (pendingStart is { } trailing)
        {
            // Silence that reaches EOF: the end is filled in when the total duration is known.
            intervals.Add(new AudioSilenceInterval(trailing, null));
        }

        intervals.Sort((left, right) => left.Start.CompareTo(right.Start));
        return new AudioSilenceAnalysis(intervals);
    }

    private static TimeSpan? ParseSeconds(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
        && double.IsFinite(seconds)
        && seconds >= 0
            ? TimeSpan.FromSeconds(seconds)
            : null;
}
