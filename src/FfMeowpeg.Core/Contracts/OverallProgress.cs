namespace FfMeowpeg.Core.Contracts;

public sealed record OverallProgress(
    int TotalJobs = 0,
    int CompletedJobs = 0,
    int FailedJobs = 0,
    int SkippedJobs = 0,
    double Percent = 0,
    TimeSpan Elapsed = default,
    TimeSpan? Remaining = null,
    bool IsIndeterminate = false,
    IReadOnlyList<SlotProgress>? Slots = null);
