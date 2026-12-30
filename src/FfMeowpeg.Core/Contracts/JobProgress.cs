namespace FfMeowpeg.Core.Contracts;

public sealed record JobProgress(
    Guid JobId,
    JobState State,
    double Percent = 0,
    TimeSpan? Processed = null,
    TimeSpan? Duration = null,
    double Speed = 0,
    double FramesPerSecond = 0,
    long? OutputSizeBytes = null,
    string? Message = null);
