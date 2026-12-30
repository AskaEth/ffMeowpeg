using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Jobs;
using FfMeowpeg.Core.Media;

namespace FfMeowpeg.App.Services;

/// <summary>
/// Keeps one <see cref="JobQueue"/> alive and replaces it when settings that shape the queue change.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="JobQueueOptions"/> is immutable and captured when a <see cref="JobQueue"/> is constructed,
/// so concurrency, conflict policy and the ffmpeg path cannot be changed on a live queue. When one of them
/// changes, a queue without queued work is replaced immediately. A queue that still has work keeps running
/// it untouched: the replacement is created once the old queue is idle, so the change applies to the next
/// batch. Nothing is ever cancelled by a settings change.
/// </para>
/// <para>
/// The shared <see cref="IProgressSink"/> observes both the old and the new queue, and the new queue calls
/// <see cref="IProgressSink.SetSlotCount"/> with the new concurrency as it is constructed.
/// </para>
/// </remarks>
public sealed class JobQueueCoordinator : IJobQueue, IDisposable
{
    private const int MaxConcurrency = 16;

    private readonly ISettingsService settings;
    private readonly MediaToolchain toolchain;
    private readonly IProcessRunner processRunner;
    private readonly IOutputPlanner outputPlanner;
    private readonly IProgressSink progressSink;
    private readonly TimeProvider timeProvider;
    private readonly object gate = new();

    private JobQueue active;
    private JobQueueOptions activeOptions;
    private JobQueueOptions? pendingOptions;
    private JobQueue? pendingDrain;
    private bool paused;
    private bool disposed;

    public JobQueueCoordinator(
        ISettingsService settings,
        MediaToolchain toolchain,
        IProcessRunner processRunner,
        IOutputPlanner outputPlanner,
        IProgressSink progressSink,
        TimeProvider timeProvider)
    {
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.toolchain = toolchain ?? throw new ArgumentNullException(nameof(toolchain));
        this.processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        this.outputPlanner = outputPlanner ?? throw new ArgumentNullException(nameof(outputPlanner));
        this.progressSink = progressSink ?? throw new ArgumentNullException(nameof(progressSink));
        this.timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

        activeOptions = CreateOptions();
        active = CreateQueue(activeOptions);
        this.settings.Changed += OnSettingsChanged;
    }

    public int Concurrency
    {
        get
        {
            lock (gate)
            {
                return active.Concurrency;
            }
        }
    }

    public IReadOnlyList<Guid> QueuedJobIds
    {
        get
        {
            lock (gate)
            {
                return active.QueuedJobIds;
            }
        }
    }

    public Guid Enqueue(JobDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        lock (gate)
        {
            // Validate before touching the queue so a missing ffmpeg produces a diagnostic error instead of
            // an anonymous process-start failure inside the job.
            if (MediaToolchain.DescribeFfmpegProblem(activeOptions.FfmpegExecutable) is { } problem)
            {
                throw new FileNotFoundException(problem, activeOptions.FfmpegExecutable);
            }

            return active.Enqueue(definition);
        }
    }

    public bool TryCancel(Guid jobId)
    {
        lock (gate)
        {
            if (active.TryCancel(jobId))
            {
                return true;
            }

            return pendingDrain is not null && pendingDrain.TryCancel(jobId);
        }
    }

    /// <summary>Number of non-terminal jobs across the active queue and a queue that is still draining.</summary>
    public int ActiveJobCount
    {
        get
        {
            lock (gate)
            {
                return CountActiveLocked();
            }
        }
    }

    /// <summary>
    /// Cancels every non-terminal job in the active queue and in a queue that is still draining after a
    /// settings change. Returns the number of jobs that were affected.
    /// </summary>
    public int CancelAll()
    {
        JobQueue[] queues;
        lock (gate)
        {
            queues = CurrentQueuesLocked();
        }

        var cancelled = 0;
        foreach (var queue in queues)
        {
            cancelled += queue.CancelAll();
        }

        return cancelled;
    }

    /// <summary>
    /// Waits until no queue owned by this coordinator has a non-terminal job. Unlike
    /// <see cref="WhenIdleAsync"/> this also waits for a draining queue that a settings change left behind.
    /// </summary>
    public async Task WaitForIdleAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            JobQueue[] queues;
            lock (gate)
            {
                if (disposed)
                {
                    return;
                }

                queues = CurrentQueuesLocked();
            }

            foreach (var queue in queues)
            {
                await queue.WhenIdleAsync(cancellationToken).ConfigureAwait(false);
            }

            lock (gate)
            {
                if (disposed || CountActiveLocked() == 0)
                {
                    return;
                }
            }
        }
    }

    public bool TryRetry(Guid jobId)
    {
        lock (gate)
        {
            return active.TryRetry(jobId);
        }
    }

    public void Pause()
    {
        lock (gate)
        {
            paused = true;
            active.Pause();
        }
    }

    public void Resume()
    {
        lock (gate)
        {
            paused = false;
            active.Resume();
        }
    }

    public Task<JobQueueSummary> WhenIdleAsync(CancellationToken cancellationToken = default)
    {
        JobQueue queue;
        lock (gate)
        {
            queue = active;
        }

        return queue.WhenIdleAsync(cancellationToken);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            settings.Changed -= OnSettingsChanged;
        }
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => ApplySettings();

    private void ApplySettings()
    {
        JobQueue? drain = null;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            var desired = CreateOptions();
            if (desired == activeOptions)
            {
                // The latest save wins. A busy queue may still hold an intermediate snapshot from an
                // earlier save, so drop it; the waiting rebuild then falls back to the current settings
                // instead of applying a value the user already reverted.
                pendingOptions = null;
                return;
            }

            if (active.QueuedJobIds.Count == 0)
            {
                ReplaceActiveLocked(desired);
                return;
            }

            pendingOptions = desired;
            if (!ReferenceEquals(pendingDrain, active))
            {
                pendingDrain = active;
                drain = active;
            }
        }

        if (drain is not null)
        {
            _ = RebuildWhenIdleAsync(drain);
        }
    }

    /// <summary>
    /// Waits for the draining queue to finish everything it still has, then swaps in a queue built from the
    /// latest pending options (or the current settings when no snapshot is pending). New work that arrives
    /// on the old queue is waited for as well; no running job is cancelled or restarted by the swap.
    /// </summary>
    private async Task RebuildWhenIdleAsync(JobQueue draining)
    {
        try
        {
            while (true)
            {
                try
                {
                    await draining.WhenIdleAsync().ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                lock (gate)
                {
                    if (disposed || !ReferenceEquals(active, draining))
                    {
                        return;
                    }

                    if (draining.QueuedJobIds.Count == 0)
                    {
                        ReplaceActiveLocked(pendingOptions ?? CreateOptions());
                        return;
                    }
                }
            }
        }
        finally
        {
            // Never leave a stale watcher marker behind: a failed rebuild (or an early exit) must let the
            // next settings save start a new watcher.
            lock (gate)
            {
                if (ReferenceEquals(pendingDrain, draining))
                {
                    pendingDrain = null;
                }
            }
        }
    }

    private void ReplaceActiveLocked(JobQueueOptions options)
    {
        active = CreateQueue(options);
        activeOptions = options;
        pendingOptions = null;
        pendingDrain = null;

        if (paused)
        {
            active.Pause();
        }
    }

    private JobQueue[] CurrentQueuesLocked()
        => pendingDrain is null || ReferenceEquals(pendingDrain, active)
            ? new[] { active }
            : new[] { active, pendingDrain };

    private int CountActiveLocked()
    {
        var count = active.ActiveJobCount;
        if (pendingDrain is not null && !ReferenceEquals(pendingDrain, active))
        {
            count += pendingDrain.ActiveJobCount;
        }

        return count;
    }

    private JobQueue CreateQueue(JobQueueOptions options) =>
        new(
            processRunner,
            outputPlanner,
            new FfprobeMediaProbe(processRunner, MediaToolchain.FfprobePathFor(options.FfmpegExecutable)),
            progressSink,
            options,
            timeProvider);

    private JobQueueOptions CreateOptions()
    {
        var current = settings.Current;
        return new JobQueueOptions
        {
            Concurrency = Math.Clamp(current.Concurrency, 1, MaxConcurrency),
            ConflictPolicy = current.ConflictPolicy,
            FfmpegExecutable = toolchain.FfmpegExecutable,
        };
    }
}
