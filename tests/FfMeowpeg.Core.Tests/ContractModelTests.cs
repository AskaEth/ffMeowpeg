using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Tests;

public sealed class ContractModelTests
{
    [Fact]
    public void MediaInfo_With_CreatesIndependentCopy()
    {
        var original = new MediaInfo(
            "input.mp4",
            "mov",
            Duration: TimeSpan.FromSeconds(5),
            Streams: []);

        var updated = original with { FormatName = "matroska" };

        Assert.Equal("mov", original.FormatName);
        Assert.Equal("matroska", updated.FormatName);
        Assert.Empty(updated.Streams!);
    }

    [Fact]
    public void SlotProgress_DefaultsToPending()
    {
        var slot = new SlotProgress(0, null, "sample.mkv");

        Assert.Equal(JobState.Pending, slot.State);
        Assert.Equal(0d, slot.Percent);
        Assert.Null(slot.JobId);
    }

    [Fact]
    public void ProcessRunResult_ReportsSuccessOnlyForCleanExit()
    {
        var success = new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
        var canceled = success with { WasCanceled = true };
        var failed = success with { ExitCode = 1 };

        Assert.True(success.Succeeded);
        Assert.False(canceled.Succeeded);
        Assert.False(failed.Succeeded);
    }
}
