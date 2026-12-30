using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Jobs;

namespace FfMeowpeg.Core.Tests.Jobs;

public sealed class ProgressAggregatorTests
{
    [Fact]
    public void OverallProgress_IsWeightedByDuration()
    {
        var aggregator = new ProgressAggregator();
        var shortJob = Guid.NewGuid();
        var longJob = Guid.NewGuid();
        aggregator.AddJob(shortJob, "short.mp4");
        aggregator.AddJob(longJob, "long.mp4");

        aggregator.Report(new JobProgress(shortJob, JobState.Completed, Percent: 100, Duration: TimeSpan.FromSeconds(10)));
        aggregator.Report(new JobProgress(longJob, JobState.Running, Percent: 50, Duration: TimeSpan.FromSeconds(40)));

        var overall = aggregator.Current;

        Assert.Equal(2, overall.TotalJobs);
        Assert.Equal(1, overall.CompletedJobs);
        Assert.Equal(60, overall.Percent, 3);
        Assert.False(overall.IsIndeterminate);
    }

    [Fact]
    public void OverallProgress_FallsBackToFileCountsWhenEveryDurationIsUnknown()
    {
        var aggregator = new ProgressAggregator();
        var completed = Guid.NewGuid();
        var running = Guid.NewGuid();
        aggregator.AddJob(completed, "completed.mp4");
        aggregator.AddJob(running, "running.mp4");
        aggregator.AddJob(Guid.NewGuid(), "pending-1.mp4");
        aggregator.AddJob(Guid.NewGuid(), "pending-2.mp4");

        aggregator.Report(new JobProgress(completed, JobState.Completed, Percent: 100));
        aggregator.Report(new JobProgress(running, JobState.Running, Percent: 50));

        var overall = aggregator.Current;

        Assert.Equal(37.5, overall.Percent, 3);
        Assert.False(overall.IsIndeterminate);
    }

    [Fact]
    public void OverallProgress_WeightsUnknownDurationsWithAverageKnownDuration()
    {
        var aggregator = new ProgressAggregator();
        var shortJob = Guid.NewGuid();
        var longJob = Guid.NewGuid();
        var unknownA = Guid.NewGuid();
        var unknownB = Guid.NewGuid();
        aggregator.AddJob(shortJob, "short.mp4");
        aggregator.AddJob(longJob, "long.mp4");
        aggregator.AddJob(unknownA, "unknown-a.mp4");
        aggregator.AddJob(unknownB, "unknown-b.mp4");

        aggregator.Report(new JobProgress(shortJob, JobState.Completed, Percent: 100, Duration: TimeSpan.FromSeconds(10)));
        aggregator.Report(new JobProgress(longJob, JobState.Queued, Percent: 0, Duration: TimeSpan.FromSeconds(100)));
        aggregator.Report(new JobProgress(unknownA, JobState.Running, Percent: 50));
        aggregator.Report(new JobProgress(unknownB, JobState.Running, Percent: 50));

        var overall = aggregator.Current;

        Assert.Equal(29.545, overall.Percent, 3);
    }

    [Fact]
    public void OverallProgress_TreatsTerminalJobsAsFinishedWork()
    {
        var aggregator = new ProgressAggregator();
        var failed = Guid.NewGuid();
        var queued = Guid.NewGuid();
        aggregator.AddJob(failed, "failed.mp4");
        aggregator.AddJob(queued, "queued.mp4");

        aggregator.Report(new JobProgress(failed, JobState.Running, Percent: 40, Duration: TimeSpan.FromSeconds(10)));
        aggregator.Report(new JobProgress(failed, JobState.Failed, Percent: 40, Duration: TimeSpan.FromSeconds(10), Message: "boom"));
        aggregator.Report(new JobProgress(queued, JobState.Queued, Percent: 0, Duration: TimeSpan.FromSeconds(30)));

        var overall = aggregator.Current;

        Assert.Equal(1, overall.FailedJobs);
        Assert.Equal(25, overall.Percent, 3);
        Assert.Equal(40, aggregator.GetJobProgress(failed)!.Percent, 3);
        Assert.Equal("boom", aggregator.GetJobProgress(failed)!.Message);
    }

    [Fact]
    public void Remaining_IsEstimatedFromCompletedThroughput()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var aggregator = new ProgressAggregator(clock);
        var finished = Guid.NewGuid();
        var pending = Guid.NewGuid();
        aggregator.AddJob(finished, "finished.mp4");
        aggregator.AddJob(pending, "pending.mp4");

        aggregator.Report(new JobProgress(finished, JobState.Running, Percent: 50, Duration: TimeSpan.FromSeconds(10)));
        clock.Advance(TimeSpan.FromSeconds(2));
        aggregator.Report(new JobProgress(finished, JobState.Completed, Percent: 100, Duration: TimeSpan.FromSeconds(10)));
        aggregator.Report(new JobProgress(pending, JobState.Queued, Duration: TimeSpan.FromSeconds(10)));

        var overall = aggregator.Current;

        Assert.NotNull(overall.Remaining);
        Assert.Equal(2, overall.Remaining.Value.TotalSeconds, 3);
        Assert.Equal(2, overall.Elapsed.TotalSeconds, 3);
        Assert.Equal(50, overall.Percent, 3);
    }

    [Fact]
    public void Remaining_IsNullWithoutCompletedSamples()
    {
        var aggregator = new ProgressAggregator();
        var running = Guid.NewGuid();
        aggregator.AddJob(running, "running.mp4");
        aggregator.Report(new JobProgress(running, JobState.Running, Percent: 50, Duration: TimeSpan.FromSeconds(10)));

        Assert.Null(aggregator.Current.Remaining);
    }

    [Fact]
    public void Slots_ExposeActiveJobsAndIdleSlots()
    {
        var aggregator = new ProgressAggregator(slotCount: 3);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        aggregator.AddJob(first, "first.mp4");
        aggregator.AddJob(second, "second.mp4");
        aggregator.AssignSlot(first, 0);
        aggregator.AssignSlot(second, 1);
        aggregator.Report(new JobProgress(
            first,
            JobState.Running,
            Percent: 25,
            Duration: TimeSpan.FromSeconds(40),
            Speed: 2));

        var slots = aggregator.Current.Slots!;

        Assert.Equal(3, slots.Count);
        Assert.Equal(first, slots[0].JobId);
        Assert.Equal("first.mp4", slots[0].FileName);
        Assert.Equal(JobState.Running, slots[0].State);
        Assert.Equal(25, slots[0].Percent, 3);
        Assert.Equal(2, slots[0].Speed, 3);
        Assert.Equal(TimeSpan.FromSeconds(15), slots[0].Remaining);
        Assert.Equal(second, slots[1].JobId);
        Assert.Null(slots[2].JobId);
        Assert.Equal(string.Empty, slots[2].FileName);

        aggregator.ReleaseSlot(first);

        Assert.Null(aggregator.Current.Slots![0].JobId);
    }

    [Fact]
    public void Events_RaiseForJobAndOverallChanges()
    {
        var aggregator = new ProgressAggregator(slotCount: 2);
        var jobEvents = 0;
        var overallEvents = 0;
        aggregator.JobProgressChanged += (_, _) => Interlocked.Increment(ref jobEvents);
        aggregator.OverallProgressChanged += (_, _) => Interlocked.Increment(ref overallEvents);
        var jobId = Guid.NewGuid();

        aggregator.AddJob(jobId, "job.mp4");
        aggregator.Report(new JobProgress(jobId, JobState.Running, Percent: 10));
        aggregator.AssignSlot(jobId, 0);
        aggregator.ReleaseSlot(jobId);

        Assert.Equal(2, jobEvents);
        Assert.Equal(4, overallEvents);
    }

    [Fact]
    public void GetJobProgress_ReturnsNullForUnknownJob()
    {
        var aggregator = new ProgressAggregator();

        Assert.Null(aggregator.GetJobProgress(Guid.NewGuid()));
    }

    [Fact]
    public void IsIndeterminate_UntilAJobFinishesWhenNoDurationIsKnown()
    {
        var aggregator = new ProgressAggregator();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        aggregator.AddJob(first, "first.mp4");
        aggregator.AddJob(second, "second.mp4");

        aggregator.Report(new JobProgress(first, JobState.Running, Percent: 0));
        Assert.True(aggregator.Current.IsIndeterminate);

        aggregator.Report(new JobProgress(first, JobState.Completed, Percent: 100));
        Assert.False(aggregator.Current.IsIndeterminate);
        Assert.Equal(50, aggregator.Current.Percent, 3);
    }

    [Fact]
    public void CompletedAndSkippedJobs_ReportFullPercentAndCountAsFinished()
    {
        var aggregator = new ProgressAggregator();
        var skipped = Guid.NewGuid();
        var running = Guid.NewGuid();
        aggregator.AddJob(skipped, "skipped.mp4");
        aggregator.AddJob(running, "running.mp4");

        aggregator.Report(new JobProgress(skipped, JobState.Skipped, Percent: 0, Duration: TimeSpan.FromSeconds(10)));
        aggregator.Report(new JobProgress(running, JobState.Running, Percent: 25, Duration: TimeSpan.FromSeconds(30)));

        var overall = aggregator.Current;

        Assert.Equal(1, overall.SkippedJobs);
        Assert.Equal(100, aggregator.GetJobProgress(skipped)!.Percent, 3);
        Assert.Equal(43.75, overall.Percent, 3);
        Assert.Null(overall.Remaining);
    }

    [Fact]
    public void Report_IgnoresStaleNonTerminalSnapshotsAfterTerminal()
    {
        var aggregator = new ProgressAggregator();
        var jobId = Guid.NewGuid();
        aggregator.AddJob(jobId, "job.mp4");
        aggregator.Report(new JobProgress(
            jobId,
            JobState.Completed,
            Percent: 100,
            Duration: TimeSpan.FromSeconds(10)));
        Assert.Equal(100, aggregator.Current.Percent, 3);

        aggregator.Report(new JobProgress(
            jobId,
            JobState.Running,
            Percent: 10,
            Duration: TimeSpan.FromSeconds(10)));
        Assert.Equal(JobState.Completed, aggregator.GetJobProgress(jobId)!.State);
        Assert.Equal(100, aggregator.Current.Percent, 3);

        aggregator.Report(new JobProgress(jobId, JobState.Queued, Percent: 0));
        Assert.Equal(JobState.Completed, aggregator.GetJobProgress(jobId)!.State);
        Assert.Equal(100, aggregator.Current.Percent, 3);

        aggregator.Report(new JobProgress(jobId, JobState.Pending));
        Assert.Equal(JobState.Pending, aggregator.GetJobProgress(jobId)!.State);
        Assert.Equal(0, aggregator.Current.Percent, 3);
    }

    [Fact]
    public void AddJob_StartsNewBatchAfterEveryJobIsTerminal()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var aggregator = new ProgressAggregator(clock, slotCount: 2);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        aggregator.AddJob(first, "first.mp4");
        aggregator.AddJob(second, "second.mp4");
        aggregator.AssignSlot(first, 0);
        aggregator.Report(new JobProgress(first, JobState.Running, Percent: 50, Duration: TimeSpan.FromSeconds(10)));
        clock.Advance(TimeSpan.FromSeconds(4));
        aggregator.Report(new JobProgress(first, JobState.Completed, Percent: 100, Duration: TimeSpan.FromSeconds(10)));
        aggregator.Report(new JobProgress(second, JobState.Completed, Percent: 100, Duration: TimeSpan.FromSeconds(10)));
        clock.Advance(TimeSpan.FromSeconds(6));

        Assert.Equal(2, aggregator.Current.TotalJobs);
        Assert.Equal(100, aggregator.Current.Percent, 3);
        Assert.Equal(10, aggregator.Current.Elapsed.TotalSeconds, 3);

        var next = Guid.NewGuid();
        aggregator.AddJob(next, "next.mp4");

        var overall = aggregator.Current;
        Assert.Equal(1, overall.TotalJobs);
        Assert.Equal(0, overall.CompletedJobs);
        Assert.Equal(0, overall.Percent, 3);
        Assert.Equal(TimeSpan.Zero, overall.Elapsed);
        Assert.Null(aggregator.GetJobProgress(first));
        Assert.Null(aggregator.GetJobProgress(second));
        Assert.Equal(JobState.Pending, aggregator.GetJobProgress(next)!.State);
        var slots = overall.Slots!;
        Assert.Equal(2, slots.Count);
        Assert.All(slots, slot => Assert.Null(slot.JobId));
        Assert.All(slots, slot => Assert.Equal(string.Empty, slot.FileName));
    }

    [Fact]
    public void AddJob_KeepsCurrentBatchWhileAnyJobIsActive()
    {
        var aggregator = new ProgressAggregator();
        var completed = Guid.NewGuid();
        var running = Guid.NewGuid();
        aggregator.AddJob(completed, "completed.mp4");
        aggregator.AddJob(running, "running.mp4");
        aggregator.Report(new JobProgress(completed, JobState.Completed, Percent: 100, Duration: TimeSpan.FromSeconds(10)));
        aggregator.Report(new JobProgress(running, JobState.Running, Percent: 50, Duration: TimeSpan.FromSeconds(10)));

        var third = Guid.NewGuid();
        aggregator.AddJob(third, "third.mp4");

        Assert.Equal(3, aggregator.Current.TotalJobs);
        Assert.Equal(1, aggregator.Current.CompletedJobs);
        Assert.Equal(50, aggregator.Current.Percent, 3);
        Assert.Equal(JobState.Completed, aggregator.GetJobProgress(completed)!.State);
    }

    [Theory]
    [InlineData(JobState.Completed)]
    [InlineData(JobState.Failed)]
    [InlineData(JobState.Cancelled)]
    [InlineData(JobState.Skipped)]
    public void AddJob_StartsNewBatchAfterEveryTerminalState(JobState terminalState)
    {
        var aggregator = new ProgressAggregator();
        var last = Guid.NewGuid();
        aggregator.AddJob(last, "last.mp4");
        aggregator.Report(new JobProgress(last, JobState.Running, Percent: 20));
        aggregator.Report(new JobProgress(last, terminalState, Percent: 20, Message: "terminal"));

        var next = Guid.NewGuid();
        aggregator.AddJob(next, "next.mp4");

        var overall = aggregator.Current;
        Assert.Equal(1, overall.TotalJobs);
        Assert.Equal(0, overall.FailedJobs);
        Assert.Equal(0, overall.SkippedJobs);
        Assert.Equal(0, overall.Percent, 3);
        Assert.Null(aggregator.GetJobProgress(last));
    }

    [Fact]
    public void AddJob_DoesNotStartNewBatchAfterRetriedJobReturnsToPending()
    {
        var aggregator = new ProgressAggregator();
        var retried = Guid.NewGuid();
        aggregator.AddJob(retried, "retried.mp4");
        aggregator.Report(new JobProgress(retried, JobState.Failed, Percent: 30, Message: "boom"));

        aggregator.Report(new JobProgress(retried, JobState.Pending));

        Assert.Equal(1, aggregator.Current.TotalJobs);
        Assert.Equal(0, aggregator.Current.FailedJobs);

        var next = Guid.NewGuid();
        aggregator.AddJob(next, "next.mp4");

        Assert.Equal(2, aggregator.Current.TotalJobs);
        Assert.Equal(0, aggregator.Current.FailedJobs);
        Assert.Equal(JobState.Pending, aggregator.GetJobProgress(retried)!.State);
    }

    [Fact]
    public void Report_IgnoresStaleProgressFromResetBatch()
    {
        var aggregator = new ProgressAggregator();
        var old = Guid.NewGuid();
        aggregator.AddJob(old, "old.mp4");
        aggregator.Report(new JobProgress(old, JobState.Completed, Percent: 100));

        var next = Guid.NewGuid();
        aggregator.AddJob(next, "next.mp4");
        Assert.Equal(1, aggregator.Current.TotalJobs);

        aggregator.Report(new JobProgress(old, JobState.Running, Percent: 40));
        aggregator.Report(new JobProgress(old, JobState.Completed, Percent: 100));

        Assert.Equal(1, aggregator.Current.TotalJobs);
        Assert.Equal(0, aggregator.Current.CompletedJobs);
        Assert.Equal(0, aggregator.Current.Percent, 3);
        Assert.Null(aggregator.GetJobProgress(old));
    }

    [Fact]
    public void Report_ReopensRetiredJobForRetryWithItsFileName()
    {
        var aggregator = new ProgressAggregator();
        var failed = Guid.NewGuid();
        aggregator.AddJob(failed, "failed.mp4");
        aggregator.Report(new JobProgress(failed, JobState.Failed, Percent: 30));

        var next = Guid.NewGuid();
        aggregator.AddJob(next, "next.mp4");
        Assert.Equal(1, aggregator.Current.TotalJobs);

        aggregator.Report(new JobProgress(failed, JobState.Pending));
        aggregator.AssignSlot(failed, 0);

        Assert.Equal(2, aggregator.Current.TotalJobs);
        Assert.Equal(0, aggregator.Current.FailedJobs);
        Assert.Equal(0, aggregator.Current.Percent, 3);
        Assert.Equal(JobState.Pending, aggregator.GetJobProgress(failed)!.State);
        Assert.Equal("failed.mp4", aggregator.Current.Slots![0].FileName);
    }

    [Fact]
    public void AddJob_ThatStartsNewBatchRaisesOnlyNewBatchEvents()
    {
        var aggregator = new ProgressAggregator(slotCount: 2);
        var old = Guid.NewGuid();
        aggregator.AddJob(old, "old.mp4");
        aggregator.Report(new JobProgress(old, JobState.Completed, Percent: 100));

        var jobEvents = new List<JobProgress>();
        var overallEvents = new List<OverallProgress>();
        aggregator.JobProgressChanged += (_, progress) => jobEvents.Add(progress);
        aggregator.OverallProgressChanged += (_, overall) => overallEvents.Add(overall);

        var next = Guid.NewGuid();
        aggregator.AddJob(next, "next.mp4");

        var jobEvent = Assert.Single(jobEvents);
        var overallEvent = Assert.Single(overallEvents);
        Assert.Equal(next, jobEvent.JobId);
        Assert.Equal(1, overallEvent.TotalJobs);
        Assert.Equal(0, overallEvent.Percent, 3);
        Assert.Equal(TimeSpan.Zero, overallEvent.Elapsed);

        aggregator.Report(new JobProgress(next, JobState.Completed, Percent: 100));

        Assert.Equal(2, jobEvents.Count);
        Assert.Equal(2, overallEvents.Count);
        Assert.Equal(100, overallEvents[^1].Percent, 3);
        Assert.Equal(100, jobEvents[^1].Percent, 3);
    }
}
