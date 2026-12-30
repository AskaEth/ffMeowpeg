using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Jobs;

namespace FfMeowpeg.Core.Diagnostics;

/// <summary>
/// Writes one <c>probe-</c> log per failed (or diagnostic) ffprobe run, next to the job logs of the
/// shared <see cref="JobLogSink"/> directory. Both the inspector and the media probe use this so a user
/// can hand back the exact argv, stdout and stderr of a file that could not be probed.
/// </summary>
/// <remarks>
/// The sink already guarantees that writing never throws and that the log directory is created on demand;
/// when it returns <c>null</c> the caller keeps its translated message without a log path.
/// </remarks>
public static class FfprobeProbeLog
{
    /// <summary>File name prefix, e.g. <c>probe-20261210-153012-1a2b3c4d-still.jpg.log</c>.</summary>
    public const string FileNamePrefix = "probe-";

    /// <summary>State written in the log header when ffprobe failed.</summary>
    public const string FailedState = "failed";

    /// <summary>State written when stdout was parsed but carried diagnostics.</summary>
    public const string ParsedWithDiagnosticsState = "parsed with diagnostics";

    private static readonly Lazy<JobLogSink> Shared = new(
        static () => new JobLogSink(),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The shared default sink used when a probe service was built without an explicit one.</summary>
    public static JobLogSink SharedSink => Shared.Value;

    public static JobLogWriteResult? TryWrite(
        JobLogSink? sink,
        string inputPath,
        string executable,
        IReadOnlyList<string> arguments,
        ProcessRunResult result,
        DateTimeOffset startedAt,
        string? note,
        string state = FailedState)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(result);

        sink ??= SharedSink;

        return sink.TryWrite(
            new JobLogContext
            {
                JobId = Guid.NewGuid(),
                InputPath = inputPath,
                Executable = executable,
                Arguments = arguments,
                ExitCode = result.ExitCode,
                StartedAt = startedAt,
                FinishedAt = DateTimeOffset.UtcNow,
                StandardOutput = result.StandardOutput,
                StandardError = result.StandardError,
                Note = note,
            },
            FileNamePrefix,
            state,
            executableLabel: "ffprobe");
    }
}
