namespace FfMeowpeg.Core.Contracts;

public enum JobState
{
    Pending,
    Probing,
    Queued,
    Running,
    Completed,
    Failed,
    Cancelled,
    Skipped
}
