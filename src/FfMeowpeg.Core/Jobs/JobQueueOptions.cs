using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Jobs;

/// <summary>Configuration for <see cref="JobQueue"/>.</summary>
public sealed record JobQueueOptions
{
    /// <summary>Number of jobs that may encode at the same time.</summary>
    public int Concurrency { get; init; } = 1;

    /// <summary>Number of jobs that may be probed and planned at the same time.</summary>
    public int ProbeConcurrency { get; init; } = 2;

    /// <summary>Executable used for every job, usually ffmpeg.</summary>
    public string FfmpegExecutable { get; init; } = "ffmpeg";

    /// <summary>Conflict policy forwarded to <see cref="IOutputPlanner"/>.</summary>
    public OutputConflictPolicy ConflictPolicy { get; init; } = OutputConflictPolicy.Rename;

    /// <summary>
    /// Failure log settings. <c>null</c> disables failure logs (tests use this to avoid writing into the
    /// real user log directory); the default writes to <see cref="JobLogOptions.DefaultDirectory"/>.
    /// </summary>
    public JobLogOptions? JobLog { get; init; } = new();

    internal void Validate()
    {
        if (Concurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(Concurrency), "Concurrency must be at least 1.");
        }

        if (ProbeConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(ProbeConcurrency), "ProbeConcurrency must be at least 1.");
        }

        if (string.IsNullOrWhiteSpace(FfmpegExecutable))
        {
            throw new ArgumentException("FfmpegExecutable must not be empty.", nameof(FfmpegExecutable));
        }

        JobLog?.Validate();
    }
}
