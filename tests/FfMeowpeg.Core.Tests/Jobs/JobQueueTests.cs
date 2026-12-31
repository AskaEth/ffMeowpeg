using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Diagnostics;
using FfMeowpeg.Core.Jobs;

namespace FfMeowpeg.Core.Tests.Jobs;

public sealed class JobQueueTests
{
    [Fact]
    public async Task Queue_RunsConfiguredNumberOfJobsConcurrently()
    {
        using var directory = new TempDirectory();
        var allStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sync = new object();
        var active = 0;
        var maxActive = 0;
        var started = 0;
        var runner = new FakeProcessRunner(async (request, _, cancellationToken) =>
        {
            lock (sync)
            {
                active++;
                maxActive = Math.Max(maxActive, active);
                if (++started == 3)
                {
                    allStarted.TrySetResult();
                }
            }

            await release.Task.WaitAsync(cancellationToken);
            lock (sync)
            {
                active--;
            }

            FakeProcessRunner.WriteOutput(request);
            return new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero);
        });
        var planner = new FakeOutputPlanner();
        var probe = new FakeMediaProbe { Handler = _ => TimeSpan.FromSeconds(10) };
        var (queue, aggregator) = CreateQueue(runner, planner, probe, concurrency: 3);
        var jobs = Enumerable.Range(0, 3).Select(index => JobFactory.Create(directory, $"job{index}")).ToArray();

        foreach (var job in jobs)
        {
            queue.Enqueue(job);
        }

        await allStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var running = aggregator.Current;
        Assert.Equal(3, runner.RequestCount);
        Assert.Equal(3, maxActive);
        var slots = running.Slots!;
        Assert.Equal(3, slots.Count);
        Assert.All(slots, slot => Assert.NotNull(slot.JobId));

        release.SetResult();
        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(3, summary.Total);
        Assert.Equal(3, summary.Completed);
        Assert.Equal(0, summary.Failed);
        Assert.Equal(0, summary.Cancelled);
        Assert.All(jobs, job =>
        {
            Assert.True(File.Exists(job.OutputPath));
            Assert.False(File.Exists(TemporaryPathFor(job.OutputPath)));
        });
        Assert.All(aggregator.Current.Slots!, slot => Assert.Null(slot.JobId));
        Assert.Equal(100, aggregator.Current.Percent, 3);
    }

    [Fact]
    public async Task Queue_UsesExpectedOutputDurationForMultiInputJobs()
    {
        using var directory = new TempDirectory();
        var runner = new FakeProcessRunner((request, _, _) =>
        {
            FakeProcessRunner.WriteOutput(request);
            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        });
        var probe = new FakeMediaProbe { Handler = _ => TimeSpan.FromSeconds(10) };
        var (queue, aggregator) = CreateQueue(runner, new FakeOutputPlanner(), probe, concurrency: 1);
        var joined = queue.Enqueue(JobFactory.Create(directory, "joined") with { ExpectedDuration = TimeSpan.FromSeconds(30) });
        var regular = queue.Enqueue(JobFactory.Create(directory, "regular"));
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(TimeSpan.FromSeconds(30), aggregator.GetJobProgress(joined)!.Duration);
        Assert.Equal(TimeSpan.FromSeconds(10), aggregator.GetJobProgress(regular)!.Duration);
    }

    [Fact]
    public async Task Queue_IsolatesFailingJob()
    {
        using var directory = new TempDirectory();
        var runner = new FakeProcessRunner((request, _, _) =>
        {
            FakeProcessRunner.WriteOutput(request);
            return Task.FromResult(request.Arguments.Contains("-fail")
                ? new ProcessRunResult(1, string.Empty, "boom: invalid data", TimeSpan.Zero)
                : new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        });
        var (queue, aggregator) = CreateQueue(runner, new FakeOutputPlanner(), concurrency: 3);
        var first = JobFactory.Create(directory, "first");
        var failing = JobFactory.Create(directory, "failing", extraArguments: "-fail");
        var last = JobFactory.Create(directory, "last");

        var firstId = queue.Enqueue(first);
        var failingId = queue.Enqueue(failing);
        var lastId = queue.Enqueue(last);
        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(3, summary.Total);
        Assert.Equal(2, summary.Completed);
        Assert.Equal(1, summary.Failed);
        Assert.Equal(JobState.Completed, aggregator.GetJobProgress(firstId)!.State);
        Assert.Equal(JobState.Completed, aggregator.GetJobProgress(lastId)!.State);
        var failed = aggregator.GetJobProgress(failingId)!;
        Assert.Equal(JobState.Failed, failed.State);
        Assert.Contains("boom", failed.Message ?? string.Empty);
        Assert.False(File.Exists(failing.OutputPath));
        Assert.False(File.Exists(directory.Combine("failing.part.mkv")));
    }

    [Fact]
    public async Task Queue_FailureMessageUsesTranslatedFfmpegError()
    {
        using var directory = new TempDirectory();
        const string stderr =
            "[h264_nvenc @ 0x000001f0] Cannot load nvcuda.dll\n"
            + "Conversion failed!";
        var runner = new FakeProcessRunner((_, _, _) =>
            Task.FromResult(new ProcessRunResult(-1, string.Empty, stderr, TimeSpan.Zero)));
        var (queue, aggregator) = CreateQueue(runner, new FakeOutputPlanner());
        var job = JobFactory.Create(directory, "nvenc-failure");

        var jobId = queue.Enqueue(job);
        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, summary.Failed);
        var failed = aggregator.GetJobProgress(jobId)!;
        Assert.Equal(JobState.Failed, failed.State);
        Assert.Contains("NVIDIA", failed.Message ?? string.Empty);
        Assert.Contains("安装或更新 NVIDIA 驱动", failed.Message ?? string.Empty);
        Assert.Contains("nvcuda.dll", failed.Message ?? string.Empty);
        Assert.DoesNotContain("Conversion failed", failed.Message ?? string.Empty);
        Assert.False(File.Exists(job.OutputPath));
    }

    [Fact]
    public async Task Queue_FailureWritesFullLogAndMessagePointsToIt()
    {
        using var directory = new TempDirectory();
        const string stdout = "frame=1\r\nframe=2\r\n";
        const string stderr =
            "[h264_nvenc @ 0x000001f0] Cannot load nvcuda.dll\r\n"
            + "Conversion failed!\r\n";
        var runner = new FakeProcessRunner((_, _, _) =>
            Task.FromResult(new ProcessRunResult(1, stdout, stderr, TimeSpan.Zero)));
        var logDirectory = directory.Combine("logs");
        var jobLog = new JobLogOptions
        {
            Directory = logDirectory,
            MaxBytes = 1024 * 1024,
        };
        var (queue, aggregator) = CreateQueue(runner, new FakeOutputPlanner(), jobLog: jobLog);
        var job = JobFactory.Create(directory, "logged-failure");

        var jobId = queue.Enqueue(job);
        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, summary.Failed);
        var failed = aggregator.GetJobProgress(jobId)!;
        Assert.Contains("完整日志：", failed.Message ?? string.Empty);
        Assert.Contains("NVIDIA", failed.Message ?? string.Empty);
        Assert.True((failed.Message?.Length ?? 0) <= FfmpegFailureMessage.DefaultMaxLength);

        var logPath = Assert.Single(Directory.GetFiles(logDirectory, "*.log"));
        Assert.Contains(Path.GetFileName(logPath), failed.Message ?? string.Empty);
        var content = File.ReadAllText(logPath);
        Assert.Contains("job id: " + jobId, content);
        Assert.Contains("exit code: 1", content);
        Assert.Contains("input: " + job.InputPath, content);
        Assert.Contains("ffmpeg: ", content);
        Assert.Contains("argv (", content);
        Assert.Contains("[0] -i", content);
        Assert.Contains("working directory: ", content);
        Assert.Contains("stdout (", content);
        Assert.Contains("frame=1\r\nframe=2", content);
        Assert.Contains("stderr (", content);
        Assert.Contains("Cannot load nvcuda.dll", content);
        Assert.Contains("Conversion failed!", content);
    }

    [Fact]
    public async Task Queue_FailureSurvivesUnwritableLogDirectory()
    {
        using var directory = new TempDirectory();
        var blocker = directory.Combine("logs-is-a-file");
        File.WriteAllText(blocker, "not a directory");
        var runner = new FakeProcessRunner((_, _, _) =>
            Task.FromResult(new ProcessRunResult(1, "stdout", "Cannot load nvcuda.dll\nConversion failed!", TimeSpan.Zero)));
        var jobLog = new JobLogOptions { Directory = blocker };
        var (queue, aggregator) = CreateQueue(runner, new FakeOutputPlanner(), jobLog: jobLog);
        var job = JobFactory.Create(directory, "unwritable-log");

        var jobId = queue.Enqueue(job);
        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, summary.Failed);
        var failed = aggregator.GetJobProgress(jobId)!;
        Assert.Equal(JobState.Failed, failed.State);
        Assert.Contains("NVIDIA", failed.Message ?? string.Empty);
        Assert.DoesNotContain("完整日志：", failed.Message ?? string.Empty);
        Assert.True(File.Exists(blocker));
    }

    [Fact]
    public async Task Queue_CancelKillsRunningJobAndDeletesPartialFile()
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
        var (queue, aggregator) = CreateQueue(runner, new FakeOutputPlanner());
        var job = JobFactory.Create(directory, "cancelled");

        var jobId = queue.Enqueue(job);
        await running.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(File.Exists(directory.Combine("cancelled.part.mkv")));
        Assert.True(queue.TryCancel(jobId));

        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, summary.Cancelled);
        Assert.Equal(0, summary.Completed);
        Assert.Equal(JobState.Cancelled, aggregator.GetJobProgress(jobId)!.State);
        Assert.False(File.Exists(directory.Combine("cancelled.part.mkv")));
        Assert.False(File.Exists(job.OutputPath));
        Assert.False(queue.TryCancel(jobId));
    }

    [Fact]
    public async Task Queue_RetriesFailedJobWithoutProbingAgain()
    {
        using var directory = new TempDirectory();
        var attempts = 0;
        var runner = new FakeProcessRunner((request, _, _) =>
        {
            FakeProcessRunner.WriteOutput(request);
            return Task.FromResult(Interlocked.Increment(ref attempts) == 1
                ? new ProcessRunResult(1, string.Empty, "transient", TimeSpan.Zero)
                : new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        });
        var probe = new FakeMediaProbe { Handler = _ => TimeSpan.FromSeconds(10) };
        var (queue, aggregator) = CreateQueue(runner, new FakeOutputPlanner(), probe);
        var job = JobFactory.Create(directory, "retry");

        var jobId = queue.Enqueue(job);
        var firstRun = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, firstRun.Failed);
        Assert.False(File.Exists(job.OutputPath));

        Assert.True(queue.TryRetry(jobId));
        var secondRun = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, secondRun.Completed);
        Assert.Equal(0, secondRun.Failed);
        Assert.Equal(2, attempts);
        Assert.Single(probe.Probed);
        Assert.Equal(JobState.Completed, aggregator.GetJobProgress(jobId)!.State);
        Assert.True(File.Exists(job.OutputPath));
        Assert.False(File.Exists(directory.Combine("retry.part.mkv")));
    }

    [Fact]
    public async Task Queue_SkipsExistingOutputAccordingToPlanner()
    {
        using var directory = new TempDirectory();
        var runner = new FakeProcessRunner((_, _, _) =>
            Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero)));
        var planner = new FakeOutputPlanner();
        var (queue, aggregator) = CreateQueue(
            runner,
            planner,
            conflictPolicy: OutputConflictPolicy.Skip);
        var job = JobFactory.Create(directory, "existing");
        File.WriteAllText(job.OutputPath, "already here");

        var jobId = queue.Enqueue(job);
        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, summary.Skipped);
        Assert.Equal(0, runner.RequestCount);
        Assert.Equal("already here", File.ReadAllText(job.OutputPath));
        Assert.Equal(JobState.Skipped, aggregator.GetJobProgress(jobId)!.State);
        Assert.Equal(100, aggregator.GetJobProgress(jobId)!.Percent, 3);
        var request = Assert.Single(planner.Requests);
        Assert.Equal(Path.GetDirectoryName(job.OutputPath), request.OutputDirectory);
        Assert.Equal(Path.GetFileNameWithoutExtension(job.OutputPath), request.FileNameTemplate);
        Assert.Equal(Path.GetExtension(job.OutputPath), request.OutputExtension);
    }

    [Fact]
    public async Task Queue_PauseStopsStartingNewJobsUntilResume()
    {
        using var directory = new TempDirectory();
        var first = JobFactory.Create(directory, "first");
        var second = JobFactory.Create(directory, "second");
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeProcessRunner(async (request, _, _) =>
        {
            if (request.Arguments.Contains(first.InputPath))
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task;
            }

            FakeProcessRunner.WriteOutput(request);
            return new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero);
        });
        var (queue, aggregator) = CreateQueue(runner, new FakeOutputPlanner());
        var firstId = queue.Enqueue(first);

        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        queue.Pause();
        var secondId = queue.Enqueue(second);
        releaseFirst.SetResult();
        await ProgressWaiter.WaitForStateAsync(aggregator, firstId, JobState.Completed);

        Assert.Equal(1, runner.RequestCount);
        Assert.NotEqual(JobState.Running, aggregator.GetJobProgress(secondId)!.State);

        queue.Resume();
        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, summary.Completed);
        Assert.Equal(2, runner.RequestCount);
    }

    [Fact]
    public async Task Queue_StartsHigherPriorityJobFirst()
    {
        using var directory = new TempDirectory();
        var runner = new FakeProcessRunner((request, _, _) =>
        {
            FakeProcessRunner.WriteOutput(request);
            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        });
        var (queue, _) = CreateQueue(runner, new FakeOutputPlanner());
        var low = JobFactory.Create(directory, "low", priority: 0);
        var high = JobFactory.Create(directory, "high", priority: 10);

        queue.Pause();
        queue.Enqueue(low);
        queue.Enqueue(high);
        queue.Resume();
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, runner.Requests.Count);
        Assert.Contains(high.InputPath, runner.Requests[0].Arguments);
        Assert.Contains(low.InputPath, runner.Requests[1].Arguments);
    }

    [Fact]
    public async Task Queue_ReportsProgressParsedFromFfmpegOutput()
    {
        using var directory = new TempDirectory();
        var runner = new FakeProcessRunner((request, progress, _) =>
        {
            FakeProcessRunner.WriteOutput(request);
            progress?.Report(new ProcessOutputLine(ProcessStream.StandardOutput, "out_time_us=5000000"));
            progress?.Report(new ProcessOutputLine(ProcessStream.StandardOutput, "fps=30.5"));
            progress?.Report(new ProcessOutputLine(ProcessStream.StandardOutput, "speed=1.25x"));
            progress?.Report(new ProcessOutputLine(ProcessStream.StandardOutput, "total_size=12345"));
            progress?.Report(new ProcessOutputLine(ProcessStream.StandardOutput, "progress=continue"));
            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        });
        var probe = new FakeMediaProbe { Handler = _ => TimeSpan.FromSeconds(10) };
        var (queue, aggregator) = CreateQueue(runner, new FakeOutputPlanner(), probe);
        var job = JobFactory.Create(directory, "progress");
        var events = new List<JobProgress>();
        var sync = new object();
        aggregator.JobProgressChanged += (_, progress) =>
        {
            lock (sync)
            {
                events.Add(progress);
            }
        };

        queue.Pause();
        var jobId = queue.Enqueue(job);
        queue.Resume();
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        JobProgress[] snapshots;
        lock (sync)
        {
            snapshots = events.ToArray();
        }

        var running = snapshots
            .Where(snapshot => snapshot.State == JobState.Running && snapshot.Percent > 0)
            .ToArray();
        Assert.Single(running);
        Assert.Equal(50, running[0].Percent, 3);
        Assert.Equal(1.25, running[0].Speed, 3);
        Assert.Equal(30.5, running[0].FramesPerSecond, 3);
        Assert.Equal(12345L, running[0].OutputSizeBytes);
        Assert.Equal(jobId, running[0].JobId);
    }

    [Fact]
    public async Task Queue_TransitionsThroughTheDocumentedStates()
    {
        using var directory = new TempDirectory();
        var runner = new FakeProcessRunner((request, _, _) =>
        {
            FakeProcessRunner.WriteOutput(request);
            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        });
        var probe = new FakeMediaProbe { Handler = _ => TimeSpan.FromSeconds(10) };
        var (queue, aggregator) = CreateQueue(runner, new FakeOutputPlanner(), probe);
        var job = JobFactory.Create(directory, "states");
        var events = new List<JobProgress>();
        var sync = new object();
        aggregator.JobProgressChanged += (_, progress) =>
        {
            lock (sync)
            {
                events.Add(progress);
            }
        };

        queue.Pause();
        queue.Enqueue(job);
        queue.Resume();
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        List<JobState> distinct;
        lock (sync)
        {
            distinct = new List<JobState>();
            foreach (var state in events.Select(item => item.State))
            {
                if (distinct.Count == 0 || distinct[^1] != state)
                {
                    distinct.Add(state);
                }
            }
        }

        Assert.Equal(
            new[] { JobState.Pending, JobState.Probing, JobState.Queued, JobState.Running, JobState.Completed },
            distinct);
    }

    [Fact]
    public async Task Queue_WhenIdleIsImmediateForEmptyQueue()
    {
        var runner = new FakeProcessRunner((_, _, _) =>
            Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero)));
        var (queue, _) = CreateQueue(runner, new FakeOutputPlanner());

        var summary = await queue.WhenIdleAsync();

        Assert.Equal(0, summary.Total);
        Assert.Empty(queue.QueuedJobIds);
    }

    [Fact]
    public async Task Queue_CompletesIdleOnlyAfterTerminalProgressReachesAggregator()
    {
        using var directory = new TempDirectory();
        var runner = new FakeProcessRunner((request, _, _) =>
        {
            FakeProcessRunner.WriteOutput(request);
            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        });
        var aggregator = new ProgressAggregator(slotCount: 1);
        var sink = new GateTerminalReportSink(aggregator);
        var queue = new JobQueue(
            runner,
            new FakeOutputPlanner(),
            new FakeMediaProbe { Handler = _ => TimeSpan.FromSeconds(10) },
            sink,
            new JobQueueOptions { Concurrency = 1 });
        var job = JobFactory.Create(directory, "gated");
        var jobId = queue.Enqueue(job);

        await sink.TerminalReportStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var idle = queue.WhenIdleAsync();
        Assert.False(idle.IsCompleted);
        Assert.NotEqual(JobState.Completed, aggregator.GetJobProgress(jobId)!.State);

        sink.ReleaseTerminalReport.SetResult();
        var summary = await idle.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, summary.Completed);
        Assert.Equal(JobState.Completed, aggregator.GetJobProgress(jobId)!.State);
        Assert.Equal(100, aggregator.Current.Percent, 3);
    }

    [Fact]
    public async Task Queue_ReplacesTheOutputArgumentEvenWhenItIsNotLast()
    {
        using var directory = new TempDirectory();
        var input = directory.Combine("middle.mp4");
        File.WriteAllText(input, "input");
        var output = directory.Combine("middle.mkv");
        var definition = new JobDefinition(
            MediaKind.Video,
            input,
            output,
            new List<string> { "-i", input, "-attach", output, "-c:v", "libx264" });
        var temporary = directory.Combine("middle.part.mkv");
        var runner = new FakeProcessRunner((request, _, _) =>
        {
            var target = request.Arguments.Single(argument => argument == temporary);
            File.WriteAllText(target, "encoded");
            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        });
        var (queue, _) = CreateQueue(runner, new FakeOutputPlanner());

        queue.Enqueue(definition);
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var request = Assert.Single(runner.Requests);
        Assert.DoesNotContain(output, request.Arguments);
        Assert.Equal(directory.Combine("middle.part.mkv"), request.Arguments[3]);
        Assert.Equal(input, request.Arguments[1]);
        Assert.Equal("libx264", request.Arguments[^1]);
        Assert.Equal(6, request.Arguments.Count);
        Assert.True(File.Exists(output));
        Assert.False(File.Exists(directory.Combine("middle.part.mkv")));
    }

    [Fact]
    public async Task Queue_KeepsInputArgumentForInPlaceTranscode()
    {
        using var directory = new TempDirectory();
        var path = directory.Combine("inplace.mp4");
        File.WriteAllText(path, "input");
        var definition = new JobDefinition(
            MediaKind.Video,
            path,
            path,
            new List<string> { "-y", "-i", path, "-c:v", "libx264", path });
        var observedArguments = new List<IReadOnlyList<string>>();
        var runner = new FakeProcessRunner((request, _, _) =>
        {
            observedArguments.Add(request.Arguments);
            FakeProcessRunner.WriteOutput(request);
            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        });
        var (queue, aggregator) = CreateQueue(
            runner,
            new FakeOutputPlanner(),
            conflictPolicy: OutputConflictPolicy.Overwrite);
        var jobId = queue.Enqueue(definition);

        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var arguments = Assert.Single(observedArguments);
        Assert.Equal(6, arguments.Count);
        Assert.Equal("-i", arguments[1]);
        Assert.Equal(path, arguments[2]);
        Assert.Equal(directory.Combine("inplace.part.mp4"), arguments[^1]);
        Assert.Single(arguments, argument => argument == path);
        Assert.Equal(1, summary.Completed);
        Assert.Equal(JobState.Completed, aggregator.GetJobProgress(jobId)!.State);
        Assert.Equal("encoded", File.ReadAllText(path));
        Assert.False(File.Exists(directory.Combine("inplace.part.mp4")));
    }

    [Fact]
    public async Task Queue_AppendsTemporaryOutputWhenOnlyTheInputMatchesTheOutputPath()
    {
        using var directory = new TempDirectory();
        var path = directory.Combine("implicit.mp4");
        File.WriteAllText(path, "input");
        var definition = new JobDefinition(
            MediaKind.Video,
            path,
            path,
            new List<string> { "-i", path, "-c", "copy" });
        var runner = new FakeProcessRunner((request, _, _) =>
        {
            FakeProcessRunner.WriteOutput(request);
            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        });
        var (queue, _) = CreateQueue(
            runner,
            new FakeOutputPlanner(),
            conflictPolicy: OutputConflictPolicy.Overwrite);

        queue.Enqueue(definition);
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var request = Assert.Single(runner.Requests);
        Assert.Equal(5, request.Arguments.Count);
        Assert.Equal(path, request.Arguments[1]);
        Assert.Equal(directory.Combine("implicit.part.mp4"), request.Arguments[^1]);
        Assert.Equal("encoded", File.ReadAllText(path));
        Assert.False(File.Exists(directory.Combine("implicit.part.mp4")));
    }

    [Fact]
    public async Task Queue_ReplacesOnlyTheLastOutputArgumentMatch()
    {
        using var directory = new TempDirectory();
        var input = directory.Combine("multi.mp4");
        File.WriteAllText(input, "input");
        var output = directory.Combine("multi.mkv");
        var definition = new JobDefinition(
            MediaKind.Video,
            input,
            output,
            new List<string> { "-i", input, "-attach", output, "-c:v", "libx264", output });
        var runner = new FakeProcessRunner((request, _, _) =>
        {
            FakeProcessRunner.WriteOutput(request);
            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        });
        var (queue, _) = CreateQueue(runner, new FakeOutputPlanner());

        queue.Enqueue(definition);
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var request = Assert.Single(runner.Requests);
        Assert.Equal(7, request.Arguments.Count);
        Assert.Equal(input, request.Arguments[1]);
        Assert.Equal(output, request.Arguments[3]);
        Assert.Equal(directory.Combine("multi.part.mkv"), request.Arguments[^1]);
        Assert.True(File.Exists(output));
        Assert.False(File.Exists(directory.Combine("multi.part.mkv")));
    }

    [Fact]
    public async Task Queue_LeavesFilterAndMetadataValuesThatContainTheOutputPathUntouched()
    {
        using var directory = new TempDirectory();
        var input = directory.Combine("filter.mp4");
        File.WriteAllText(input, "input");
        var output = directory.Combine("filter.mkv");
        var drawText = "drawtext=text=" + output;
        var comment = "comment=" + output;
        var definition = new JobDefinition(
            MediaKind.Video,
            input,
            output,
            new List<string> { "-i", input, "-vf", drawText, "-metadata", comment, output });
        var runner = new FakeProcessRunner((request, _, _) =>
        {
            FakeProcessRunner.WriteOutput(request);
            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        });
        var (queue, _) = CreateQueue(runner, new FakeOutputPlanner());

        queue.Enqueue(definition);
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var request = Assert.Single(runner.Requests);
        Assert.Equal(7, request.Arguments.Count);
        Assert.Equal(drawText, request.Arguments[3]);
        Assert.Equal(comment, request.Arguments[5]);
        Assert.Equal(directory.Combine("filter.part.mkv"), request.Arguments[^1]);
        Assert.True(File.Exists(output));
        Assert.False(File.Exists(directory.Combine("filter.part.mkv")));
    }

    [Fact]
    public void CancelSafely_IgnoresDisposedCancellationSource()
    {
        var cancellation = new CancellationTokenSource();
        cancellation.Dispose();

        JobQueue.CancelSafely(cancellation);
    }

    [Fact]
    public void CancelSafely_RequestsCancellationOnLiveSource()
    {
        using var cancellation = new CancellationTokenSource();

        JobQueue.CancelSafely(cancellation);

        Assert.True(cancellation.IsCancellationRequested);
    }

    [Fact]
    public async Task Queue_CancelsRetriedAttemptAfterFailure()
    {
        using var directory = new TempDirectory();
        var attempts = 0;
        var secondAttemptStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeProcessRunner(async (request, _, cancellationToken) =>
        {
            FakeProcessRunner.WriteOutput(request);
            if (Interlocked.Increment(ref attempts) == 1)
            {
                return new ProcessRunResult(1, string.Empty, "transient", TimeSpan.Zero);
            }

            secondAttemptStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero);
        });
        var (queue, aggregator) = CreateQueue(runner, new FakeOutputPlanner());
        var job = JobFactory.Create(directory, "retry-cancel");

        var jobId = queue.Enqueue(job);
        var firstRun = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, firstRun.Failed);

        Assert.True(queue.TryRetry(jobId));
        await secondAttemptStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(queue.TryCancel(jobId));

        var secondRun = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, secondRun.Cancelled);
        Assert.Equal(JobState.Cancelled, aggregator.GetJobProgress(jobId)!.State);
        Assert.False(File.Exists(job.OutputPath));
        Assert.False(File.Exists(directory.Combine("retry-cancel.part.mkv")));
    }

    private static string TemporaryPathFor(string outputPath) =>
        Path.Combine(
            Path.GetDirectoryName(outputPath)!,
            Path.GetFileNameWithoutExtension(outputPath) + ".part" + Path.GetExtension(outputPath));

    private static (JobQueue Queue, ProgressAggregator Aggregator) CreateQueue(
        FakeProcessRunner runner,
        FakeOutputPlanner planner,
        FakeMediaProbe? probe = null,
        int concurrency = 1,
        OutputConflictPolicy conflictPolicy = OutputConflictPolicy.Rename,
        JobLogOptions? jobLog = null,
        TimeProvider? timeProvider = null)
    {
        var aggregator = new ProgressAggregator(slotCount: concurrency);
        var queue = new JobQueue(
            runner,
            planner,
            probe ?? new FakeMediaProbe { Handler = _ => TimeSpan.FromSeconds(10) },
            aggregator,
            new JobQueueOptions
            {
                Concurrency = concurrency,
                ConflictPolicy = conflictPolicy,
                JobLog = jobLog,
            },
            timeProvider);
        return (queue, aggregator);
    }
}
