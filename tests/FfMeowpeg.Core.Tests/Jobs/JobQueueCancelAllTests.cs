using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Jobs;

namespace FfMeowpeg.Core.Tests.Jobs;

public sealed class JobQueueCancelAllTests
{
    [Fact]
    public async Task CancelAll_CancelsRunningJobAndDeletesPartialFile()
    {
        using var directory = new TempDirectory();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeProcessRunner(async (request, _, cancellationToken) =>
        {
            FakeProcessRunner.WriteOutput(request, "partial");
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero);
        });
        var (queue, aggregator) = CreateQueue(runner);
        var job = JobFactory.Create(directory, "cancel-all-running");

        var jobId = queue.Enqueue(job);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, queue.ActiveJobCount);

        Assert.Equal(1, queue.CancelAll());
        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, summary.Cancelled);
        Assert.Equal(0, summary.Completed);
        Assert.Equal(JobState.Cancelled, aggregator.GetJobProgress(jobId)!.State);
        Assert.Equal(0, queue.ActiveJobCount);
        Assert.Equal(0, queue.CancelAll());
        Assert.False(File.Exists(directory.Combine("cancel-all-running.part.mkv")));
        Assert.False(File.Exists(job.OutputPath));
    }

    [Fact]
    public async Task CancelAll_CancelsPendingJobsAndIsIdempotent()
    {
        using var directory = new TempDirectory();
        var runner = new FakeProcessRunner((_, _, _) =>
            Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero)));
        var (queue, aggregator) = CreateQueue(runner);
        queue.Pause();
        var first = JobFactory.Create(directory, "pending-first");
        var second = JobFactory.Create(directory, "pending-second");
        var firstId = queue.Enqueue(first);
        var secondId = queue.Enqueue(second);

        Assert.Equal(2, queue.ActiveJobCount);
        Assert.Equal(2, queue.CancelAll());
        Assert.Equal(0, queue.CancelAll());
        Assert.Equal(0, queue.ActiveJobCount);

        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, summary.Cancelled);
        Assert.Equal(JobState.Cancelled, aggregator.GetJobProgress(firstId)!.State);
        Assert.Equal(JobState.Cancelled, aggregator.GetJobProgress(secondId)!.State);
        Assert.Equal(0, runner.RequestCount);
        queue.Resume();
    }

    [Fact]
    public async Task CancelAll_CancelsProbingJob()
    {
        using var directory = new TempDirectory();
        var probe = new GatedMediaProbe();
        var runner = new FakeProcessRunner((_, _, _) =>
            Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero)));
        var (queue, aggregator) = CreateQueue(runner, probe);
        var job = JobFactory.Create(directory, "cancel-all-probing");

        var jobId = queue.Enqueue(job);
        await probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, queue.ActiveJobCount);

        Assert.Equal(1, queue.CancelAll());
        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, summary.Cancelled);
        Assert.Equal(JobState.Cancelled, aggregator.GetJobProgress(jobId)!.State);
        Assert.Equal(0, queue.ActiveJobCount);
        Assert.Equal(0, runner.RequestCount);
    }

    [Fact]
    public async Task CancelAll_CancelsQueuedJobWhileAnotherRuns()
    {
        using var directory = new TempDirectory();
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeProcessRunner(async (request, _, cancellationToken) =>
        {
            FakeProcessRunner.WriteOutput(request, "partial");
            running.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero);
        });
        var (queue, aggregator) = CreateQueue(runner);
        var first = JobFactory.Create(directory, "cancel-all-runner");
        var second = JobFactory.Create(directory, "cancel-all-queued");

        var firstId = queue.Enqueue(first);
        await running.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var secondId = queue.Enqueue(second);
        await ProgressWaiter.WaitForStateAsync(aggregator, secondId, JobState.Queued);
        Assert.Equal(2, queue.ActiveJobCount);

        Assert.Equal(2, queue.CancelAll());
        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, summary.Cancelled);
        Assert.Equal(0, summary.Completed);
        Assert.Equal(JobState.Cancelled, aggregator.GetJobProgress(firstId)!.State);
        Assert.Equal(JobState.Cancelled, aggregator.GetJobProgress(secondId)!.State);
        Assert.Equal(0, queue.ActiveJobCount);
        Assert.False(File.Exists(directory.Combine("cancel-all-runner.part.mkv")));
        Assert.False(File.Exists(first.OutputPath));
        Assert.False(File.Exists(second.OutputPath));
    }

    [Fact]
    public async Task ActiveJobCount_TracksNonTerminalJobs()
    {
        using var directory = new TempDirectory();
        var runner = new FakeProcessRunner((_, _, _) =>
            Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero)));
        var (queue, _) = CreateQueue(runner);
        queue.Pause();
        var first = queue.Enqueue(JobFactory.Create(directory, "count-first"));
        queue.Enqueue(JobFactory.Create(directory, "count-second"));
        queue.Enqueue(JobFactory.Create(directory, "count-third"));

        Assert.Equal(3, queue.ActiveJobCount);
        Assert.True(queue.TryCancel(first));
        Assert.Equal(2, queue.ActiveJobCount);

        Assert.Equal(2, queue.CancelAll());
        Assert.Equal(0, queue.ActiveJobCount);
        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(3, summary.Cancelled);
    }

    private static (JobQueue Queue, ProgressAggregator Aggregator) CreateQueue(
        IProcessRunner runner,
        IMediaProbe? probe = null,
        int concurrency = 1)
    {
        var aggregator = new ProgressAggregator(slotCount: concurrency);
        var queue = new JobQueue(
            runner,
            new FakeOutputPlanner(),
            probe,
            aggregator,
            new JobQueueOptions
            {
                Concurrency = concurrency,
                JobLog = null,
            });
        return (queue, aggregator);
    }

    private sealed class GatedMediaProbe : IMediaProbe
    {
        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<MediaInfo> ProbeAsync(string path, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new MediaInfo(path, "test");
        }
    }
}
