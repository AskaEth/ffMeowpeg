namespace FfMeowpeg.Core.Contracts;

public sealed record SlotProgress(
    int SlotIndex,
    Guid? JobId,
    string FileName,
    JobState State = JobState.Pending,
    double Percent = 0,
    double Speed = 0,
    TimeSpan? Remaining = null,
    string? Message = null);
