namespace FfMeowpeg.Core.Contracts;

public interface IProgressAggregator
{
    OverallProgress Current { get; }

    JobProgress? GetJobProgress(Guid jobId);

    event EventHandler<JobProgress>? JobProgressChanged;

    event EventHandler<OverallProgress>? OverallProgressChanged;
}
