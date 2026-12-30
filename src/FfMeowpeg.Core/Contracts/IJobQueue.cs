namespace FfMeowpeg.Core.Contracts;

public sealed record JobQueueSummary(
    int Total,
    int Completed,
    int Failed,
    int Cancelled,
    int Skipped,
    TimeSpan Elapsed);

public interface IJobQueue
{
    int Concurrency { get; }

    IReadOnlyList<Guid> QueuedJobIds { get; }

    Guid Enqueue(JobDefinition definition);

    bool TryCancel(Guid jobId);

    bool TryRetry(Guid jobId);

    void Pause();

    void Resume();

    Task<JobQueueSummary> WhenIdleAsync(CancellationToken cancellationToken = default);
}
