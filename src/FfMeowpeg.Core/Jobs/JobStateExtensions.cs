using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Jobs;

internal static class JobStateExtensions
{
    public static bool IsTerminal(this JobState state)
        => state is JobState.Completed or JobState.Failed or JobState.Cancelled or JobState.Skipped;
}
