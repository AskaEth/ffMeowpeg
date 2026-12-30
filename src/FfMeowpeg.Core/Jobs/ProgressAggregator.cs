using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Jobs;

/// <summary>
/// Aggregates per-job progress into the UI-facing <see cref="IProgressAggregator"/> model.
/// </summary>
/// <remarks>
/// <para>
/// Overall progress is weighted by source duration. A job without a known duration is weighted with the
/// average known duration, so a batch without any duration information degrades to plain file-count
/// weighting. Terminal jobs (including failed, cancelled and skipped ones) count as finished work.
/// </para>
/// <para>
/// Remaining time is estimated from the throughput of completed jobs; when no throughput sample exists it
/// falls back to the job completion rate, and it is <c>null</c> until one of the two is available.
/// <see cref="OverallProgress.IsIndeterminate"/> is set while no duration is known and no job has finished,
/// because only file-count progress can be reported then.
/// </para>
/// <para>
/// Records form a batch. Once every registered job is terminal, the next <see cref="AddJob"/> starts a new batch:
/// the finished records and their slot assignments are dropped and the elapsed/ETA baseline restarts, so the
/// overall model does not carry a previous run's counts into the next one. Adding a job while any job is still
/// active keeps accumulating into the current batch. Jobs dropped by a reset are retired: a later non-pending
/// snapshot for one of them is ignored, while a <see cref="JobState.Pending"/> report (a retry) re-registers it.
/// </para>
/// </remarks>
public sealed class ProgressAggregator : IProgressAggregator, IProgressSink
{
    private sealed class JobRecord
    {
        public JobRecord(Guid id, string fileName)
        {
            Id = id;
            FileName = fileName;
        }

        public Guid Id { get; }

        public string FileName { get; set; }

        public JobState State { get; set; } = JobState.Pending;

        public TimeSpan? Duration { get; set; }

        public TimeSpan? Processed { get; set; }

        public double Percent { get; set; }

        public double Speed { get; set; }

        public double FramesPerSecond { get; set; }

        public long? OutputSizeBytes { get; set; }

        public string? Message { get; set; }

        public DateTimeOffset? StartedAt { get; set; }

        public DateTimeOffset? FinishedAt { get; set; }

        public TimeSpan WallTime { get; set; }
    }

    private readonly object _gate = new();
    private readonly Dictionary<Guid, JobRecord> _jobs = new();
    private readonly Dictionary<Guid, string> _retiredJobs = new();
    private readonly Dictionary<Guid, int> _slots = new();
    private readonly TimeProvider _timeProvider;
    private DateTimeOffset? _startedAt;
    private int _slotCount;

    public ProgressAggregator(TimeProvider? timeProvider = null, int slotCount = 1)
    {
        if (slotCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(slotCount), "Slot count must be at least 1.");
        }

        _timeProvider = timeProvider ?? TimeProvider.System;
        _slotCount = slotCount;
    }

    public OverallProgress Current
    {
        get
        {
            lock (_gate)
            {
                return BuildOverallLocked(_timeProvider.GetUtcNow());
            }
        }
    }

    public event EventHandler<JobProgress>? JobProgressChanged;

    public event EventHandler<OverallProgress>? OverallProgressChanged;

    public JobProgress? GetJobProgress(Guid jobId)
    {
        lock (_gate)
        {
            return _jobs.TryGetValue(jobId, out var job) ? ToProgress(job) : null;
        }
    }

    public void SetSlotCount(int slotCount)
    {
        if (slotCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(slotCount), "Slot count must be at least 1.");
        }

        OverallProgress? overall = null;
        lock (_gate)
        {
            if (_slotCount == slotCount)
            {
                return;
            }

            _slotCount = slotCount;
            overall = BuildOverallLocked(_timeProvider.GetUtcNow());
        }

        RaiseOverall(overall);
    }

    public void AddJob(Guid jobId, string fileName)
    {
        JobProgress progress;
        OverallProgress overall;
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (!_jobs.TryGetValue(jobId, out var job))
            {
                if (IsBatchFinishedLocked())
                {
                    StartNewBatchLocked(now);
                }

                job = new JobRecord(jobId, fileName);
                _jobs.Add(jobId, job);
                _retiredJobs.Remove(jobId);
            }
            else if (!string.IsNullOrEmpty(fileName))
            {
                job.FileName = fileName;
            }

            _startedAt ??= now;
            progress = ToProgress(job);
            overall = BuildOverallLocked(now);
        }

        RaiseJob(progress);
        RaiseOverall(overall);
    }

    public void Report(JobProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);

        JobProgress snapshot;
        OverallProgress overall;
        lock (_gate)
        {
            if (!_jobs.TryGetValue(progress.JobId, out var job))
            {
                var retired = _retiredJobs.TryGetValue(progress.JobId, out var retiredName);
                if (retired && progress.State != JobState.Pending)
                {
                    return;
                }

                if (retired)
                {
                    _retiredJobs.Remove(progress.JobId);
                }

                job = new JobRecord(progress.JobId, retiredName ?? string.Empty);
                _jobs.Add(progress.JobId, job);
                _startedAt ??= _timeProvider.GetUtcNow();
            }

            if (!Apply(job, progress, _timeProvider.GetUtcNow()))
            {
                return;
            }

            snapshot = ToProgress(job);
            overall = BuildOverallLocked(_timeProvider.GetUtcNow());
        }

        RaiseJob(snapshot);
        RaiseOverall(overall);
    }

    public void AssignSlot(Guid jobId, int slotIndex)
    {
        if (slotIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(slotIndex), "Slot index must not be negative.");
        }

        OverallProgress? overall = null;
        lock (_gate)
        {
            if (!_jobs.ContainsKey(jobId))
            {
                return;
            }

            if (_slots.TryGetValue(jobId, out var current) && current == slotIndex)
            {
                return;
            }

            _slots[jobId] = slotIndex;
            overall = BuildOverallLocked(_timeProvider.GetUtcNow());
        }

        RaiseOverall(overall);
    }

    public void ReleaseSlot(Guid jobId)
    {
        OverallProgress? overall = null;
        lock (_gate)
        {
            if (!_slots.Remove(jobId))
            {
                return;
            }

            overall = BuildOverallLocked(_timeProvider.GetUtcNow());
        }

        RaiseOverall(overall);
    }

    private static bool Apply(JobRecord job, JobProgress progress, DateTimeOffset now)
    {
        if (job.State.IsTerminal()
            && progress.State is JobState.Probing or JobState.Queued or JobState.Running)
        {
            return false;
        }

        var previous = job.State;

        if (progress.State == JobState.Pending)
        {
            job.StartedAt = null;
            job.FinishedAt = null;
            job.WallTime = TimeSpan.Zero;
            job.Processed = null;
            job.OutputSizeBytes = null;
        }

        if (progress.State == JobState.Running && previous != JobState.Running)
        {
            job.StartedAt = now;
            job.FinishedAt = null;
            job.WallTime = TimeSpan.Zero;
        }

        if (progress.State.IsTerminal() && !previous.IsTerminal())
        {
            var startedAt = job.StartedAt ?? now;
            var wallTime = now - startedAt;
            job.WallTime = wallTime > TimeSpan.Zero ? wallTime : TimeSpan.Zero;
            job.FinishedAt = now;
        }

        job.State = progress.State;
        if (progress.Duration.HasValue)
        {
            job.Duration = progress.Duration;
        }

        if (progress.Processed.HasValue)
        {
            job.Processed = progress.Processed;
        }

        job.Percent = progress.State is JobState.Completed or JobState.Skipped
            ? 100
            : Math.Clamp(progress.Percent, 0, 100);
        job.Speed = progress.Speed;
        job.FramesPerSecond = progress.FramesPerSecond;
        if (progress.OutputSizeBytes.HasValue)
        {
            job.OutputSizeBytes = progress.OutputSizeBytes;
        }

        job.Message = progress.Message;
        return true;
    }

    private static JobProgress ToProgress(JobRecord job)
        => new(
            job.Id,
            job.State,
            job.Percent,
            job.Processed,
            job.Duration,
            job.Speed,
            job.FramesPerSecond,
            job.OutputSizeBytes,
            job.Message);

    private bool IsBatchFinishedLocked()
        => _jobs.Count > 0 && _jobs.Values.All(job => job.State.IsTerminal());

    private void StartNewBatchLocked(DateTimeOffset now)
    {
        _retiredJobs.Clear();
        foreach (var job in _jobs.Values)
        {
            _retiredJobs[job.Id] = job.FileName;
        }

        _jobs.Clear();
        _slots.Clear();
        _startedAt = now;
    }

    private OverallProgress BuildOverallLocked(DateTimeOffset now)
    {
        var jobs = _jobs.Values;
        var total = jobs.Count;
        var completed = 0;
        var failed = 0;
        var skipped = 0;
        var finished = 0;
        var knownDurationSeconds = 0d;
        var knownDurationCount = 0;

        foreach (var job in jobs)
        {
            switch (job.State)
            {
                case JobState.Completed:
                    completed++;
                    finished++;
                    break;
                case JobState.Failed:
                    failed++;
                    finished++;
                    break;
                case JobState.Skipped:
                    skipped++;
                    finished++;
                    break;
                case JobState.Cancelled:
                    finished++;
                    break;
            }

            if (job.Duration is { TotalSeconds: > 0 } duration)
            {
                knownDurationSeconds += duration.TotalSeconds;
                knownDurationCount++;
            }
        }

        var averageDuration = knownDurationCount > 0 ? knownDurationSeconds / knownDurationCount : 1;

        var totalWeight = 0d;
        var achievedWeight = 0d;
        foreach (var job in jobs)
        {
            var weight = job.Duration is { TotalSeconds: > 0 } duration ? duration.TotalSeconds : averageDuration;
            var fraction = job.State.IsTerminal() ? 1 : Math.Clamp(job.Percent, 0, 100) / 100;
            totalWeight += weight;
            achievedWeight += weight * fraction;
        }

        var percent = totalWeight > 0 ? Math.Clamp(achievedWeight / totalWeight * 100, 0, 100) : 0;
        var elapsed = _startedAt is { } startedAt ? now - startedAt : TimeSpan.Zero;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        return new OverallProgress(
            TotalJobs: total,
            CompletedJobs: completed,
            FailedJobs: failed,
            SkippedJobs: skipped,
            Percent: percent,
            Elapsed: elapsed,
            Remaining: EstimateRemainingLocked(jobs, total, finished, elapsed, averageDuration),
            IsIndeterminate: total > 0 && knownDurationCount == 0 && finished == 0,
            Slots: BuildSlotsLocked());
    }

    private static TimeSpan? EstimateRemainingLocked(
        Dictionary<Guid, JobRecord>.ValueCollection jobs,
        int total,
        int finished,
        TimeSpan elapsed,
        double averageDuration)
    {
        if (total == 0)
        {
            return null;
        }

        if (finished >= total)
        {
            return TimeSpan.Zero;
        }

        var completedMediaSeconds = 0d;
        var completedWallSeconds = 0d;
        foreach (var job in jobs)
        {
            if (job.State == JobState.Completed
                && job.Duration is { TotalSeconds: > 0 } duration
                && job.WallTime > TimeSpan.Zero)
            {
                completedMediaSeconds += duration.TotalSeconds;
                completedWallSeconds += job.WallTime.TotalSeconds;
            }
        }

        var remainingMediaSeconds = 0d;
        var activeJobs = 0;
        foreach (var job in jobs)
        {
            if (job.State.IsTerminal())
            {
                continue;
            }

            activeJobs++;
            var weight = job.Duration is { TotalSeconds: > 0 } duration ? duration.TotalSeconds : averageDuration;
            remainingMediaSeconds += weight * (1 - Math.Clamp(job.Percent, 0, 100) / 100);
        }

        if (completedWallSeconds > 0 && completedMediaSeconds > 0)
        {
            var rate = completedMediaSeconds / completedWallSeconds;
            return TimeSpan.FromSeconds(Math.Max(0, remainingMediaSeconds / rate));
        }

        var completedJobs = jobs.Count(job => job.State == JobState.Completed);
        if (completedJobs > 0 && elapsed.TotalSeconds > 0)
        {
            var rate = completedJobs / elapsed.TotalSeconds;
            return TimeSpan.FromSeconds(activeJobs / rate);
        }

        return null;
    }

    private IReadOnlyList<SlotProgress> BuildSlotsLocked()
    {
        var count = _slotCount;
        foreach (var index in _slots.Values)
        {
            if (index + 1 > count)
            {
                count = index + 1;
            }
        }

        var jobBySlot = new Guid?[count];
        foreach (var pair in _slots)
        {
            if (pair.Value >= 0 && pair.Value < count)
            {
                jobBySlot[pair.Value] = pair.Key;
            }
        }

        var slots = new SlotProgress[count];
        for (var index = 0; index < count; index++)
        {
            slots[index] = jobBySlot[index] is { } jobId && _jobs.TryGetValue(jobId, out var job)
                ? new SlotProgress(
                    index,
                    jobId,
                    job.FileName,
                    job.State,
                    job.Percent,
                    job.Speed,
                    SlotRemaining(job),
                    job.Message)
                : new SlotProgress(index, null, string.Empty);
        }

        return slots;
    }

    private static TimeSpan? SlotRemaining(JobRecord job)
    {
        if (job.State != JobState.Running || job.Speed <= 0 || job.Duration is not { TotalSeconds: > 0 } duration)
        {
            return null;
        }

        var remaining = duration.TotalSeconds * (1 - Math.Clamp(job.Percent, 0, 100) / 100);
        return TimeSpan.FromSeconds(Math.Max(0, remaining / job.Speed));
    }

    private void RaiseJob(JobProgress progress) => JobProgressChanged?.Invoke(this, progress);

    private void RaiseOverall(OverallProgress? overall)
    {
        if (overall is not null)
        {
            OverallProgressChanged?.Invoke(this, overall);
        }
    }
}
