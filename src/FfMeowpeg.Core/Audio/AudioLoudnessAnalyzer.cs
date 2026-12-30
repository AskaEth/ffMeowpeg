using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Diagnostics;
using FfMeowpeg.Core.Execution;
using FfMeowpeg.Core.Jobs;

namespace FfMeowpeg.Core.Audio;

/// <summary>The measured fields ffmpeg's two-pass loudnorm run reports as JSON strings.</summary>
public sealed record LoudnormMeasurement(
    string InputI,
    string InputTp,
    string InputLra,
    string InputThresh,
    string TargetOffset);

/// <summary>
/// Result of an EBU R128 or peak analysis. When <see cref="FellBackToSinglePass"/> is set the caller can
/// still build a valid job with the single-pass filter and should surface <see cref="Warning"/>.
/// </summary>
public sealed record AudioLoudnessAnalysis(
    LoudnormMeasurement? Loudnorm = null,
    double? PeakGainDb = null,
    bool FellBackToSinglePass = false,
    string? Warning = null);

/// <summary>
/// Runs the analysis pass for loudness normalisation with <see cref="IProcessRunner"/>: ffmpeg's
/// <c>loudnorm ... print_format=json</c> for two-pass EBU R128 and <c>volumedetect</c> for peak
/// normalisation. Parse failures degrade to the single-pass recipe instead of failing the job.
/// </summary>
public sealed class AudioLoudnessAnalyzer
{
    private static readonly Regex PeakRegex = new(
        @"max_volume:\s*(-?\d+(?:\.\d+)?)\s*dB",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly IProcessRunner _runner;
    private readonly string _ffmpegPath;
    private readonly JobLogSink? _logSink;

    public AudioLoudnessAnalyzer(IProcessRunner runner, string ffmpegPath = "ffmpeg", JobLogSink? logSink = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpegPath);
        _ffmpegPath = ffmpegPath;
        _logSink = logSink;
    }

    public async Task<AudioLoudnessAnalysis> AnalyzeAsync(
        string inputPath,
        AudioLoudnessSettings settings,
        AudioTrim? trim = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        if (settings.Mode == AudioLoudnessMode.None)
        {
            return new AudioLoudnessAnalysis();
        }

        try
        {
            var request = new ProcessRunRequest(_ffmpegPath, BuildAnalysisArguments(inputPath, settings, trim));
            var startedAt = DateTimeOffset.UtcNow;
            var result = await _runner.RunAsync(request, progress: null, cancellationToken).ConfigureAwait(false);

            if (result.WasCanceled)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            if (!result.Succeeded)
            {
                return new AudioLoudnessAnalysis(
                    FellBackToSinglePass: settings.Mode == AudioLoudnessMode.EbuR128,
                    Warning: DescribeFailure(settings.Mode, result, request, inputPath, startedAt));
            }

            if (settings.Mode == AudioLoudnessMode.EbuR128)
            {
                var measurement = ParseLoudnormJson(result.StandardError)
                    ?? ParseLoudnormJson(result.StandardOutput);
                return measurement is null
                    ? new AudioLoudnessAnalysis(
                        FellBackToSinglePass: true,
                        Warning: "未能解析 loudnorm 分析结果，已回退单遍响度标准化。")
                    : new AudioLoudnessAnalysis(measurement);
            }

            var peak = ParsePeakDb(result.StandardError) ?? ParsePeakDb(result.StandardOutput);
            if (peak is null)
            {
                return new AudioLoudnessAnalysis(Warning: "未能解析峰值电平，已跳过峰值归一化。");
            }

            var gain = settings.PeakTargetDb - peak.Value;
            return double.IsFinite(gain)
                ? new AudioLoudnessAnalysis(PeakGainDb: gain)
                : new AudioLoudnessAnalysis(Warning: "峰值归一化增益无效，已跳过。");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new AudioLoudnessAnalysis(
                FellBackToSinglePass: settings.Mode == AudioLoudnessMode.EbuR128,
                Warning: "响度分析失败，已回退单遍处理：" + exception.Message);
        }
    }

    public IReadOnlyList<string> BuildAnalysisArguments(
        string inputPath,
        AudioLoudnessSettings settings,
        AudioTrim? trim = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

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

        var filter = settings.Mode switch
        {
            AudioLoudnessMode.EbuR128 =>
                "loudnorm="
                + $"I={FormatDouble(settings.TargetLoudnessLufs)}"
                + $":TP={FormatDouble(settings.TruePeakDb)}"
                + $":LRA={FormatDouble(settings.LoudnessRangeLu)}"
                + ":print_format=json",
            AudioLoudnessMode.Peak => "volumedetect",
            _ => throw new ArgumentOutOfRangeException(nameof(settings), settings.Mode, "Unknown loudness mode."),
        };

        builder.AddOption("-af", filter);
        builder.AddRawArguments("-f", "null", "-");
        return builder.Build();
    }

    public static LoudnormMeasurement? ParseLoudnormJson(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text[start..(end + 1)]);
            var root = document.RootElement;
            var inputI = GetString(root, "input_i");
            var inputTp = GetString(root, "input_tp");
            var inputLra = GetString(root, "input_lra");
            var inputThresh = GetString(root, "input_thresh");
            var offset = GetString(root, "target_offset");

            if (!IsFiniteNumber(inputI)
                || !IsFiniteNumber(inputTp)
                || !IsFiniteNumber(inputLra)
                || !IsFiniteNumber(inputThresh)
                || !IsFiniteNumber(offset))
            {
                return null;
            }

            return new LoudnormMeasurement(inputI!, inputTp!, inputLra!, inputThresh!, offset!);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static double? ParsePeakDb(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var match = PeakRegex.Match(text);
        if (!match.Success
            || !double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var peak)
            || !double.IsFinite(peak))
        {
            return null;
        }

        return peak;
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()?.Trim()
            : null;

    private static bool IsFiniteNumber(string? value) =>
        value is not null
        && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
        && double.IsFinite(parsed);

    private string DescribeFailure(
        AudioLoudnessMode mode,
        ProcessRunResult result,
        ProcessRunRequest request,
        string inputPath,
        DateTimeOffset startedAt)
    {
        var prefix = mode == AudioLoudnessMode.EbuR128
            ? "响度分析失败，已回退单遍响度标准化"
            : "峰值分析失败";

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
            // No log could be written: keep the previous raw-line copy so the user still sees something.
            var detail = result.StandardError
                .Split('\n')
                .Select(line => line.Trim())
                .LastOrDefault(line => line.Length > 0);
            return detail is null
                ? $"{prefix}：ffmpeg 退出码 {result.ExitCode}。"
                : $"{prefix}：{Truncate(detail, 200)}";
        }

        var info = FfmpegErrorTranslator.Default.Translate(result.ExitCode, result.StandardError);
        var suggestion = string.IsNullOrWhiteSpace(info.Suggestion) ? info.Explanation : info.Suggestion;
        var path = FfmpegFailureMessage.ShortenPath(log.Path, _logSink?.LocalAppDataRoot, 200);
        return $"{prefix}：{info.Title}。{suggestion}；完整日志：{path}";
    }

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..length];

    private static string FormatDouble(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
