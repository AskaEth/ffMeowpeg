using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Jobs;

/// <summary>
/// Receives queue and per-job progress from <see cref="JobQueue"/>.
/// Implementations must be thread-safe: reports arrive from scheduler and encoder threads.
/// </summary>
public interface IProgressSink
{
    /// <summary>Sets how many slots the aggregated model exposes.</summary>
    void SetSlotCount(int slotCount);

    /// <summary>Registers a job and its display name before the first <see cref="Report"/> call.</summary>
    void AddJob(Guid jobId, string fileName);

    /// <summary>Reports a new snapshot of a job (state, percent, speed, message).</summary>
    void Report(JobProgress progress);

    /// <summary>Marks the job as occupying the given slot.</summary>
    void AssignSlot(Guid jobId, int slotIndex);

    /// <summary>Frees the slot occupied by the job, if any.</summary>
    void ReleaseSlot(Guid jobId);
}
