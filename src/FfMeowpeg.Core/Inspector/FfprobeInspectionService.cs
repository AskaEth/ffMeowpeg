using System.Text.Json;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Diagnostics;
using FfMeowpeg.Core.Jobs;

namespace FfMeowpeg.Core.Inspector;

/// <summary>
/// Runs <c>ffprobe</c> with the inspector flag set and returns the raw JSON plus extracted fields
/// and a bounded JSON tree. The service is UI-agnostic and safe to call concurrently.
/// </summary>
/// <remarks>
/// <para>
/// A non-zero exit code is not treated as a failure by itself: ffprobe often prints a complete
/// <c>format</c>/<c>streams</c> document for a damaged file and still exits 1. <see
/// cref="FfprobeOutputPolicy"/> decides from stdout alone whether the output is usable; only empty or
/// non-JSON output raises <see cref="FileInspectionException"/>.
/// </para>
/// <para>
/// Every failure, and every parse that carries diagnostics, writes a <c>probe-</c> log through <see
/// cref="JobLogSink"/>. When the log cannot be written the exception keeps the translated message without
/// a log path, so logging never changes whether the inspection fails.
/// </para>
/// </remarks>
public sealed class FfprobeInspectionService : IFfprobeInspectionService
{
    private static readonly IReadOnlyList<string> InspectionArguments =
    [
        "-v", "error",
        "-print_format", "json",
        "-show_format",
        "-show_streams",
        "-show_chapters",
        "-show_programs",
        "-show_error",
    ];

    private readonly IProcessRunner _runner;
    private readonly Func<string> _ffprobePathProvider;
    private readonly JobLogSink? _logSink;

    public FfprobeInspectionService(IProcessRunner runner, string ffprobePath = "ffprobe", JobLogSink? logSink = null)
        : this(runner, CreatePathProvider(ffprobePath), logSink)
    {
    }

    public FfprobeInspectionService(
        IProcessRunner runner,
        Func<string> ffprobePathProvider,
        JobLogSink? logSink = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _ffprobePathProvider = ffprobePathProvider ?? throw new ArgumentNullException(nameof(ffprobePathProvider));
        _logSink = logSink;
    }

    public async Task<FileInspection> InspectAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();

        var ffprobePath = _ffprobePathProvider();
        if (string.IsNullOrWhiteSpace(ffprobePath))
        {
            throw new InvalidOperationException("The ffprobe executable path is not configured.");
        }

        var arguments = new List<string>(InspectionArguments.Count + 2);
        arguments.AddRange(InspectionArguments);
        arguments.Add("-i");
        arguments.Add(path);

        var startedAt = DateTimeOffset.UtcNow;
        var result = await _runner
            .RunAsync(
                new ProcessRunRequest(ffprobePath, arguments),
                progress: null,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (result.WasCanceled)
        {
            throw new OperationCanceledException(
                $"ffprobe was canceled while inspecting '{path}'.",
                cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();

        switch (FfprobeOutputPolicy.ClassifyStdout(result.StandardOutput))
        {
            case FfprobeStdoutKind.Empty:
                throw CreateFailure(
                    path,
                    ffprobePath,
                    arguments,
                    result,
                    startedAt,
                    $"ffprobe produced no JSON output for '{path}'.",
                    "stdout empty");
            case FfprobeStdoutKind.InvalidJson:
                throw CreateFailure(
                    path,
                    ffprobePath,
                    arguments,
                    result,
                    startedAt,
                    $"ffprobe returned unreadable JSON for '{path}'.",
                    "stdout is not one JSON object");
        }

        FileInspection inspection;
        try
        {
            inspection = InspectionParser.Parse(result.StandardOutput, path) with { ProbeDuration = result.Duration };
        }
        catch (Exception exception) when (exception is JsonException or FormatException or ArgumentException)
        {
            throw CreateFailure(
                path,
                ffprobePath,
                arguments,
                result,
                startedAt,
                $"ffprobe returned unreadable JSON for '{path}'.",
                "stdout is not one JSON object",
                exception);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var diagnostics = FfprobeOutputPolicy.ComposeDiagnostics(
            inspection.Diagnostics,
            result.ExitCode,
            result.StandardError);
        if (diagnostics.Count == inspection.Diagnostics.Count)
        {
            return inspection;
        }

        WriteProbeLog(
            path,
            ffprobePath,
            arguments,
            result,
            startedAt,
            result.ExitCode == 0
                ? "parsed with stderr diagnostics"
                : "parsed despite a non-zero exit code",
            FfprobeProbeLog.ParsedWithDiagnosticsState);

        return inspection with { Diagnostics = diagnostics };
    }

    private FileInspectionException CreateFailure(
        string path,
        string ffprobePath,
        IReadOnlyList<string> arguments,
        ProcessRunResult result,
        DateTimeOffset startedAt,
        string reason,
        string note,
        Exception? innerException = null)
    {
        var log = WriteProbeLog(path, ffprobePath, arguments, result, startedAt, note, FfprobeProbeLog.FailedState);
        var message = ProbeFailureText.ComposeFailure(
            result.ExitCode,
            result.StandardError,
            reason,
            log?.Path,
            LogLocalAppDataRoot);

        return new FileInspectionException(
            message,
            result.StandardError,
            result.StandardOutput,
            innerException,
            log?.Path);
    }

    private JobLogWriteResult? WriteProbeLog(
        string path,
        string ffprobePath,
        IReadOnlyList<string> arguments,
        ProcessRunResult result,
        DateTimeOffset startedAt,
        string note,
        string state) =>
        FfprobeProbeLog.TryWrite(_logSink, path, ffprobePath, arguments, result, startedAt, note, state);

    private string LogLocalAppDataRoot => (_logSink ?? FfprobeProbeLog.SharedSink).LocalAppDataRoot;

    private static Func<string> CreatePathProvider(string ffprobePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ffprobePath);
        var resolved = ffprobePath;
        return () => resolved;
    }
}
