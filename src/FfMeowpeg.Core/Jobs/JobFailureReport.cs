using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Diagnostics;

namespace FfMeowpeg.Core.Jobs;

/// <summary>User-facing result of one failed ffmpeg run, ready for a dialog or the job list.</summary>
/// <param name="Title">Translated headline, or the caller's fallback when no rule matched.</param>
/// <param name="Message">Suggestion with the full-log path, or the raw-line form when no log was written.</param>
/// <param name="Log">The written log, or <c>null</c> when logging was disabled or failed.</param>
public sealed record JobFailurePresentation(string Title, string Message, JobLogWriteResult? Log);

/// <summary>
/// Turns a failed direct ffmpeg run (not routed through <see cref="JobQueue"/>) into a translated,
/// log-backed presentation. The image page uses this for frame extraction and sequence composition,
/// which run ffmpeg without a queue entry.
/// </summary>
public static class JobFailureReport
{
    public static JobFailurePresentation DescribeProcessFailure(
        ProcessRunResult result,
        Guid jobId,
        string inputPath,
        string? outputPath,
        string executable,
        IReadOnlyList<string> arguments,
        DateTimeOffset startedAt,
        string fallbackTitle,
        JobLogSink? logSink = null,
        string? workingDirectory = null,
        DateTimeOffset? finishedAt = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(arguments);

        var info = FfmpegErrorTranslator.Default.Translate(result.ExitCode, result.StandardError);
        var log = logSink?.TryWrite(new JobLogContext
        {
            JobId = jobId,
            InputPath = inputPath,
            OutputPath = outputPath,
            Executable = executable,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            ExitCode = result.ExitCode,
            StartedAt = startedAt,
            FinishedAt = finishedAt ?? DateTimeOffset.UtcNow,
            StandardOutput = result.StandardOutput,
            StandardError = result.StandardError,
        });

        return new JobFailurePresentation(
            FfmpegFailureMessage.TitleOf(info, fallbackTitle),
            FfmpegFailureMessage.ComposeSuggestion(info, log?.Path, logSink?.LocalAppDataRoot),
            log);
    }
}
