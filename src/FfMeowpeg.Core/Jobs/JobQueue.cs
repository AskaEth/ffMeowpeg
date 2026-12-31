using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Diagnostics;

namespace FfMeowpeg.Core.Jobs;

/// <summary>
/// Schedules <see cref="JobDefinition"/> instances across a fixed number of encoding slots.
/// </summary>
/// <remarks>
/// <para>
/// Jobs are probed and planned first (at most <see cref="JobQueueOptions.ProbeConcurrency"/> at a time) and
/// then run on the first free slot. A ready job waits while a strictly higher-priority job is still being
/// probed, so priority is not lost to probe timing. Pausing stops scheduling new work but never touches
/// running jobs; cancelling a running job cancels its <see cref="IProcessRunner"/> call, which is expected
/// to kill the process tree. A job that throws is reported as failed and never stops the rest of the queue.
/// </para>
/// <para>
/// ffmpeg receives <see cref="JobDefinition.Arguments"/> with its output argument replaced by the planner's
/// temporary path. The output argument is the last argument that equals the requested or planned output path
/// and is not consumed by an <c>-i</c> input option, so an in-place transcode (input path equal to output path)
/// keeps reading its input and writes to a temporary file that keeps the container extension
/// (<c>clip.part.mp4</c>), which lets ffmpeg pick the muxer without an explicit <c>-f</c>. Arguments that
/// merely contain the output path as part of a filter or metadata value are left alone. When no argument
/// matches, the temporary path is appended. The planner receives the output directory, the file name without
/// extension and the extension including its leading dot.
/// </para>
/// </remarks>
public sealed class JobQueue : IJobQueue
{
    private sealed class JobEntry
    {
        public JobEntry(Guid id, JobDefinition definition, long sequence)
        {
            Id = id;
            Definition = definition;
            Sequence = sequence;
        }

        public Guid Id { get; }

        public JobDefinition Definition { get; }

        public long Sequence { get; }

        public JobState State { get; set; } = JobState.Pending;

        public TimeSpan? Duration { get; set; }

        public TimeSpan? Processed { get; set; }

        public bool ProbeCompleted { get; set; }

        public OutputPlan? Plan { get; set; }

        public CancellationTokenSource? Cancellation { get; set; }

        public double Percent { get; set; }

        public double Speed { get; set; }

        public double FramesPerSecond { get; set; }

        public long? OutputSizeBytes { get; set; }

        public string? Message { get; set; }

        public int? SlotIndex { get; set; }
    }

    private sealed class SynchronousProgress : IProgress<ProcessOutputLine>
    {
        private readonly Action<ProcessOutputLine> _handler;

        public SynchronousProgress(Action<ProcessOutputLine> handler)
        {
            _handler = handler;
        }

        public void Report(ProcessOutputLine value) => _handler(value);
    }

    private sealed class NullProgressSink : IProgressSink
    {
        public static NullProgressSink Instance { get; } = new();

        public void SetSlotCount(int slotCount)
        {
        }

        public void AddJob(Guid jobId, string fileName)
        {
        }

        public void Report(JobProgress progress)
        {
        }

        public void AssignSlot(Guid jobId, int slotIndex)
        {
        }

        public void ReleaseSlot(Guid jobId)
        {
        }
    }

    private readonly IProcessRunner _processRunner;
    private readonly IOutputPlanner _outputPlanner;
    private readonly IMediaProbe? _mediaProbe;
    private readonly IProgressSink _progressSink;
    private readonly JobQueueOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly JobLogSink? _jobLogSink;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, JobEntry> _jobs = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly Guid?[] _slots;

    private Task? _pump;
    private TaskCompletionSource<JobQueueSummary>? _idleSignal;
    private bool _paused;
    private long _sequence;
    private DateTimeOffset? _firstEnqueueAt;
    private int _unpublishedTerminalTransitions;

    public JobQueue(
        IProcessRunner processRunner,
        IOutputPlanner outputPlanner,
        IMediaProbe? mediaProbe = null,
        IProgressSink? progressSink = null,
        JobQueueOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        ArgumentNullException.ThrowIfNull(outputPlanner);

        _processRunner = processRunner;
        _outputPlanner = outputPlanner;
        _mediaProbe = mediaProbe;
        _options = options ?? new JobQueueOptions();
        _options.Validate();
        _progressSink = progressSink ?? NullProgressSink.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _jobLogSink = _options.JobLog is { } logOptions ? new JobLogSink(logOptions, _timeProvider) : null;
        _jobLogSink?.Cleanup();
        _slots = new Guid?[_options.Concurrency];
        _progressSink.SetSlotCount(_options.Concurrency);
    }

    public int Concurrency => _options.Concurrency;

    /// <summary>All jobs that have not reached a terminal state, in scheduling order.</summary>
    public IReadOnlyList<Guid> QueuedJobIds
    {
        get
        {
            lock (_gate)
            {
                return SchedulingOrder()
                    .Where(job => !job.State.IsTerminal())
                    .Select(job => job.Id)
                    .ToArray();
            }
        }
    }

    /// <summary>Number of jobs that have not reached a terminal state yet.</summary>
    public int ActiveJobCount
    {
        get
        {
            lock (_gate)
            {
                return _jobs.Values.Count(job => !job.State.IsTerminal());
            }
        }
    }

    public Guid Enqueue(JobDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        var jobId = Guid.NewGuid();
        var fileName = Path.GetFileName(definition.InputPath);
        var now = _timeProvider.GetUtcNow();
        JobProgress pending;
        lock (_gate)
        {
            if (AllTerminalLocked())
            {
                _firstEnqueueAt = now;
            }
            else
            {
                _firstEnqueueAt ??= now;
            }

            var job = new JobEntry(jobId, definition, ++_sequence);
            _jobs.Add(jobId, job);
            pending = CreateProgress(job);
        }

        _progressSink.AddJob(jobId, fileName);
        Publish(pending);

        lock (_gate)
        {
            EnsurePumpLocked();
        }

        Signal();
        return jobId;
    }

    public bool TryCancel(Guid jobId)
    {
        CancellationTokenSource? cancellation = null;
        JobEntry? terminal = null;
        lock (_gate)
        {
            if (!_jobs.TryGetValue(jobId, out var job))
            {
                return false;
            }

            switch (job.State)
            {
                case JobState.Pending:
                case JobState.Queued:
                    terminal = job;
                    break;
                case JobState.Probing:
                case JobState.Running:
                    cancellation = job.Cancellation;
                    break;
                default:
                    return false;
            }
        }

        if (terminal is not null)
        {
            CompleteJob(terminal, JobState.Cancelled, "cancelled");
        }
        else
        {
            CancelSafely(cancellation);
        }

        return true;
    }

    /// <summary>
    /// Cancels every job that has not reached a terminal state and returns how many were affected.
    /// </summary>
    /// <remarks>
    /// Pending and queued jobs are moved to <see cref="JobState.Cancelled"/> under the queue lock so the
    /// pump cannot start them after they have been counted. Probing and running jobs lose their token,
    /// which kills the process tree through <see cref="IProcessRunner"/>; their cleanup follows the normal
    /// cancellation path. Calling this repeatedly is safe: jobs that are already terminal are skipped.
    /// </remarks>
    public int CancelAll()
    {
        var cancelled = 0;
        var terminalTransitions = new List<JobProgress>();
        var releasedSlots = new List<Guid>();
        var cancellations = new List<CancellationTokenSource>();
        lock (_gate)
        {
            foreach (var job in SchedulingOrder())
            {
                if (job.State.IsTerminal())
                {
                    continue;
                }

                cancelled++;
                switch (job.State)
                {
                    case JobState.Pending:
                    case JobState.Queued:
                        job.State = JobState.Cancelled;
                        job.Message = "cancelled";
                        if (job.SlotIndex is not null)
                        {
                            ReleaseSlotLocked(job);
                            releasedSlots.Add(job.Id);
                        }

                        terminalTransitions.Add(CreateProgress(job));
                        _unpublishedTerminalTransitions++;
                        break;
                    case JobState.Probing:
                    case JobState.Running:
                        if (job.Cancellation is { } cancellation)
                        {
                            cancellations.Add(cancellation);
                        }

                        break;
                }
            }
        }

        foreach (var transition in terminalTransitions)
        {
            PublishTransition(transition);
        }

        foreach (var jobId in releasedSlots)
        {
            NotifySink(() => _progressSink.ReleaseSlot(jobId));
        }

        foreach (var cancellation in cancellations)
        {
            CancelSafely(cancellation);
        }

        if (cancelled > 0)
        {
            Signal();
        }

        return cancelled;
    }

    public bool TryRetry(Guid jobId)
    {
        JobProgress? pending = null;
        lock (_gate)
        {
            if (!_jobs.TryGetValue(jobId, out var job)
                || job.State is not (JobState.Failed or JobState.Cancelled))
            {
                return false;
            }

            job.State = JobState.Pending;
            job.Message = null;
            job.Percent = 0;
            job.Processed = null;
            job.Speed = 0;
            job.FramesPerSecond = 0;
            job.OutputSizeBytes = null;
            job.Plan = null;
            job.Cancellation?.Dispose();
            job.Cancellation = null;
            pending = CreateProgress(job);
        }

        if (pending is not null)
        {
            Publish(pending);
        }

        lock (_gate)
        {
            EnsurePumpLocked();
        }

        Signal();
        return true;
    }

    public void Pause()
    {
        lock (_gate)
        {
            _paused = true;
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            _paused = false;
            EnsurePumpLocked();
        }

        Signal();
    }

    public Task<JobQueueSummary> WhenIdleAsync(CancellationToken cancellationToken = default)
    {
        Task<JobQueueSummary> task;
        lock (_gate)
        {
            if (AllTerminalLocked() && _unpublishedTerminalTransitions == 0)
            {
                task = Task.FromResult(BuildSummaryLocked());
            }
            else
            {
                _idleSignal ??= new TaskCompletionSource<JobQueueSummary>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                task = _idleSignal.Task;
            }
        }

        return cancellationToken.CanBeCanceled ? task.WaitAsync(cancellationToken) : task;
    }

    private async Task PumpAsync()
    {
        while (true)
        {
            var transitions = new List<JobProgress>();
            var toPrepare = new List<JobEntry>();
            var toRun = new List<JobEntry>();
            lock (_gate)
            {
                if (AllTerminalLocked())
                {
                    _pump = null;
                    CompleteIdleLocked();
                    return;
                }

                if (!_paused)
                {
                    ScheduleProbesLocked(toPrepare, transitions);
                    ScheduleRunsLocked(toRun, transitions);
                }
            }

            foreach (var transition in transitions)
            {
                PublishTransition(transition);
            }

            foreach (var job in toRun)
            {
                if (job.SlotIndex is { } slotIndex)
                {
                    NotifySink(() => _progressSink.AssignSlot(job.Id, slotIndex));
                }
            }

            foreach (var job in toPrepare)
            {
                StartPrepare(job);
            }

            foreach (var job in toRun)
            {
                StartRun(job);
            }

            if (toPrepare.Count == 0 && toRun.Count == 0 && transitions.Count > 0)
            {
                continue;
            }

            await _wake.WaitAsync().ConfigureAwait(false);
        }
    }

    private void ScheduleProbesLocked(List<JobEntry> toPrepare, List<JobProgress> transitions)
    {
        var probing = _jobs.Values.Count(job => job.State == JobState.Probing);
        foreach (var job in SchedulingOrder().Where(job => job.State == JobState.Pending).ToList())
        {
            if (probing >= _options.ProbeConcurrency)
            {
                break;
            }

            job.State = JobState.Probing;
            job.Plan = null;
            job.Cancellation?.Dispose();
            job.Cancellation = new CancellationTokenSource();
            probing++;
            toPrepare.Add(job);
            transitions.Add(CreateProgress(job));
        }
    }

    private void ScheduleRunsLocked(List<JobEntry> toRun, List<JobProgress> transitions)
    {
        var running = _jobs.Values.Count(job => job.State == JobState.Running);
        var highestWaitingPriority = SchedulingOrder()
            .Where(job => job.State is JobState.Pending or JobState.Probing)
            .Select(job => job.Definition.Priority)
            .DefaultIfEmpty(int.MinValue)
            .First();
        foreach (var job in SchedulingOrder().Where(job => job.State == JobState.Queued).ToList())
        {
            if (running >= _options.Concurrency)
            {
                break;
            }

            if (job.Definition.Priority < highestWaitingPriority)
            {
                break;
            }

            if (job.Plan is null)
            {
                job.State = JobState.Failed;
                job.Message = "output plan missing";
                _unpublishedTerminalTransitions++;
                transitions.Add(CreateProgress(job));
                continue;
            }

            if (job.Plan.Action == OutputPlanAction.Skip)
            {
                job.State = JobState.Skipped;
                job.Percent = 100;
                job.Message = "output already exists";
                _unpublishedTerminalTransitions++;
                transitions.Add(CreateProgress(job));
                continue;
            }

            if (!TryAllocateSlotLocked(job, out var slotIndex))
            {
                break;
            }

            job.State = JobState.Running;
            job.SlotIndex = slotIndex;
            running++;
            toRun.Add(job);
            transitions.Add(CreateProgress(job));
        }
    }

    private void StartPrepare(JobEntry job)
    {
        var cancellation = job.Cancellation;
        if (cancellation is null)
        {
            return;
        }

        _ = Task.Run(() => PrepareJobAsync(job, cancellation));
    }

    private void StartRun(JobEntry job)
    {
        var cancellation = job.Cancellation;
        if (cancellation is null)
        {
            return;
        }

        _ = Task.Run(() => RunJobAsync(job, cancellation));
    }

    private async Task PrepareJobAsync(JobEntry job, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        // The first input can be shorter than the output of a concatenation.
        var duration = job.Definition.ExpectedDuration ?? job.Duration;
        OutputPlan plan;
        try
        {
            if (_mediaProbe is not null && !job.ProbeCompleted)
            {
                var media = await _mediaProbe.ProbeAsync(job.Definition.InputPath, token).ConfigureAwait(false);
                duration ??= media.Duration;
            }

            token.ThrowIfCancellationRequested();
            plan = _outputPlanner.Plan(CreatePlanRequest(job.Definition));
            token.ThrowIfCancellationRequested();
            var directory = Path.GetDirectoryName(plan.OutputPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            CompleteJob(job, JobState.Cancelled, "cancelled");
            return;
        }
        catch (Exception ex)
        {
            CompleteJob(job, JobState.Failed, "prepare failed: " + ex.Message);
            return;
        }

        JobProgress? queued = null;
        lock (_gate)
        {
            if (job.State != JobState.Probing || job.Cancellation != cancellation)
            {
                return;
            }

            job.ProbeCompleted = true;
            job.Duration = duration;
            job.Plan = plan;
            job.State = JobState.Queued;
            queued = CreateProgress(job);
        }

        if (token.IsCancellationRequested)
        {
            CompleteJob(job, JobState.Cancelled, "cancelled");
            return;
        }

        if (queued is not null)
        {
            Publish(queued);
        }

        Signal();
    }

    private async Task RunJobAsync(JobEntry job, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        var plan = job.Plan;
        if (plan is null)
        {
            CompleteJob(job, JobState.Failed, "output plan missing");
            return;
        }

        ProcessRunRequest? request = null;
        var startedAt = _timeProvider.GetUtcNow();
        try
        {
            var parser = new FfmpegProgressParser();
            var progress = new SynchronousProgress(line => OnOutputLine(job, cancellation, parser, line));
            request = new ProcessRunRequest(_options.FfmpegExecutable, BuildArguments(job.Definition, plan));
            var result = await _processRunner.RunAsync(request, progress, token).ConfigureAwait(false);

            if (result.WasCanceled || token.IsCancellationRequested)
            {
                FinishCancelled(job, plan);
                return;
            }

            if (!result.Succeeded)
            {
                FinishFailed(job, plan, request, result, startedAt);
                return;
            }

            long? size;
            try
            {
                size = CommitOutput(plan);
            }
            catch (Exception ex)
            {
                DeleteTemporary(plan);
                CompleteJob(job, JobState.Failed, "commit failed: " + ex.Message);
                return;
            }

            CompleteJob(job, JobState.Completed, null, size, 100);
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(job, plan);
        }
        catch (Exception ex)
        {
            FinishFailed(job, plan, request, ex, startedAt);
        }
    }

    private void OnOutputLine(
        JobEntry job,
        CancellationTokenSource cancellation,
        FfmpegProgressParser parser,
        ProcessOutputLine line)
    {
        if (line.Stream != ProcessStream.StandardOutput)
        {
            return;
        }

        var sample = parser.Accept(line.Text);
        if (sample is not { } value)
        {
            return;
        }

        JobProgress? transition = null;
        lock (_gate)
        {
            if (job.State != JobState.Running || job.Cancellation != cancellation)
            {
                return;
            }

            if (value.Processed.HasValue)
            {
                job.Processed = value.Processed;
            }

            if (job.Duration is { TotalSeconds: > 0 } duration && job.Processed is { } processed)
            {
                job.Percent = Math.Clamp(processed.TotalSeconds / duration.TotalSeconds * 100, 0, 100);
            }

            job.Speed = value.Speed;
            job.FramesPerSecond = value.FramesPerSecond;
            if (value.OutputSizeBytes.HasValue)
            {
                job.OutputSizeBytes = value.OutputSizeBytes;
            }

            transition = CreateProgress(job);
        }

        if (transition is not null)
        {
            Publish(transition);
        }
    }

    private void FinishCancelled(JobEntry job, OutputPlan plan)
    {
        DeleteTemporary(plan);
        CompleteJob(job, JobState.Cancelled, "cancelled");
    }

    private void FinishFailed(
        JobEntry job,
        OutputPlan plan,
        ProcessRunRequest? request,
        ProcessRunResult result,
        DateTimeOffset startedAt)
    {
        DeleteTemporary(plan);
        var info = FfmpegErrorTranslator.Default.Translate(result.ExitCode, result.StandardError);
        var log = WriteFailureLog(job, plan, request, result.ExitCode, result.StandardOutput, result.StandardError, startedAt, note: null);
        var message = FfmpegFailureMessage.Compose(info, log?.Path, _jobLogSink?.LocalAppDataRoot);
        CompleteJob(job, JobState.Failed, message);
    }

    private void FinishFailed(
        JobEntry job,
        OutputPlan plan,
        ProcessRunRequest? request,
        Exception exception,
        DateTimeOffset startedAt)
    {
        DeleteTemporary(plan);
        var log = WriteFailureLog(
            job,
            plan,
            request,
            exitCode: -1,
            standardOutput: null,
            standardError: null,
            startedAt,
            note: exception.GetType().Name + ": " + exception.Message);
        var message = exception.Message;
        if (log is not null)
        {
            message = FfmpegFailureMessage.AppendLogPath(message, log.Path, _jobLogSink?.LocalAppDataRoot);
        }

        CompleteJob(job, JobState.Failed, message);
    }

    private JobLogWriteResult? WriteFailureLog(
        JobEntry job,
        OutputPlan plan,
        ProcessRunRequest? request,
        int exitCode,
        string? standardOutput,
        string? standardError,
        DateTimeOffset startedAt,
        string? note)
    {
        if (_jobLogSink is null)
        {
            return null;
        }

        return _jobLogSink.TryWrite(new JobLogContext
        {
            JobId = job.Id,
            InputPath = job.Definition.InputPath,
            OutputPath = plan.OutputPath,
            Executable = request?.FileName ?? _options.FfmpegExecutable,
            Arguments = request?.Arguments ?? Array.Empty<string>(),
            WorkingDirectory = request?.WorkingDirectory,
            ExitCode = exitCode,
            StartedAt = startedAt,
            FinishedAt = _timeProvider.GetUtcNow(),
            StandardOutput = standardOutput,
            StandardError = standardError,
            Note = note,
        });
    }

    private void CompleteJob(
        JobEntry job,
        JobState state,
        string? message,
        long? outputSize = null,
        double? percent = null)
    {
        JobProgress? transition = null;
        var releasedSlot = false;
        lock (_gate)
        {
            if (job.State.IsTerminal())
            {
                return;
            }

            job.State = state;
            job.Message = message;
            if (outputSize.HasValue)
            {
                job.OutputSizeBytes = outputSize;
            }

            if (percent.HasValue)
            {
                job.Percent = percent.Value;
            }

            if (job.SlotIndex is not null)
            {
                ReleaseSlotLocked(job);
                releasedSlot = true;
            }

            transition = CreateProgress(job);
            _unpublishedTerminalTransitions++;
        }

        if (transition is not null)
        {
            Publish(transition);
        }

        if (releasedSlot)
        {
            NotifySink(() => _progressSink.ReleaseSlot(job.Id));
        }

        lock (_gate)
        {
            MarkTerminalPublishedLocked();
        }

        Signal();
    }

    private void PublishTransition(JobProgress transition)
    {
        Publish(transition);
        if (!transition.State.IsTerminal())
        {
            return;
        }

        lock (_gate)
        {
            MarkTerminalPublishedLocked();
        }
    }

    private void MarkTerminalPublishedLocked()
    {
        if (_unpublishedTerminalTransitions > 0)
        {
            _unpublishedTerminalTransitions--;
        }

        CompleteIdleLocked();
    }

    private void CompleteIdleLocked()
    {
        if (_unpublishedTerminalTransitions > 0 || !AllTerminalLocked() || _idleSignal is not { } signal)
        {
            return;
        }

        _idleSignal = null;
        signal.TrySetResult(BuildSummaryLocked());
    }

    private bool TryAllocateSlotLocked(JobEntry job, out int slotIndex)
    {
        for (var index = 0; index < _slots.Length; index++)
        {
            if (_slots[index] is null)
            {
                _slots[index] = job.Id;
                slotIndex = index;
                return true;
            }
        }

        slotIndex = -1;
        return false;
    }

    private void ReleaseSlotLocked(JobEntry job)
    {
        if (job.SlotIndex is not { } slot)
        {
            return;
        }

        if (slot >= 0 && slot < _slots.Length && _slots[slot] == job.Id)
        {
            _slots[slot] = null;
        }

        job.SlotIndex = null;
    }

    private void EnsurePumpLocked()
    {
        if (_pump is null && _jobs.Values.Any(job => !job.State.IsTerminal()))
        {
            _pump = Task.Run(PumpAsync);
        }
    }

    private void Signal()
    {
        _wake.Release();
    }

    private IEnumerable<JobEntry> SchedulingOrder()
        => _jobs.Values
            .OrderByDescending(job => job.Definition.Priority)
            .ThenBy(job => job.Sequence);

    private bool AllTerminalLocked() => _jobs.Values.All(job => job.State.IsTerminal());

    private JobQueueSummary BuildSummaryLocked()
    {
        var completed = 0;
        var failed = 0;
        var cancelled = 0;
        var skipped = 0;
        foreach (var job in _jobs.Values)
        {
            switch (job.State)
            {
                case JobState.Completed:
                    completed++;
                    break;
                case JobState.Failed:
                    failed++;
                    break;
                case JobState.Cancelled:
                    cancelled++;
                    break;
                case JobState.Skipped:
                    skipped++;
                    break;
            }
        }

        var elapsed = _firstEnqueueAt is { } startedAt ? _timeProvider.GetUtcNow() - startedAt : TimeSpan.Zero;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        return new JobQueueSummary(_jobs.Count, completed, failed, cancelled, skipped, elapsed);
    }

    private static JobProgress CreateProgress(JobEntry job)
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

    private OutputPlanRequest CreatePlanRequest(JobDefinition definition)
    {
        var outputPath = definition.OutputPath;
        var directory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrEmpty(directory))
        {
            directory = Directory.GetCurrentDirectory();
        }

        return new OutputPlanRequest(
            definition.InputPath,
            directory,
            Path.GetFileNameWithoutExtension(outputPath),
            Path.GetExtension(outputPath),
            _options.ConflictPolicy);
    }

    private static IReadOnlyList<string> BuildArguments(JobDefinition definition, OutputPlan plan)
    {
        var arguments = new List<string>(definition.Arguments);
        var outputIndex = FindOutputArgumentIndex(arguments, definition.OutputPath, plan.OutputPath);
        if (outputIndex >= 0)
        {
            arguments[outputIndex] = plan.TemporaryPath;
        }
        else
        {
            arguments.Add(plan.TemporaryPath);
        }

        return arguments;
    }

    /// <summary>
    /// Returns the index of the output argument, scanning from the end because ffmpeg takes its output last.
    /// Values consumed by an <c>-i</c> option are inputs and never qualify, which keeps an in-place transcode
    /// (input path equal to output path) pointing at the original file.
    /// </summary>
    private static int FindOutputArgumentIndex(
        IReadOnlyList<string> arguments,
        string outputPath,
        string plannedOutputPath)
    {
        for (var index = arguments.Count - 1; index >= 0; index--)
        {
            if (IsInputArgument(arguments, index))
            {
                continue;
            }

            if (PathsEqual(arguments[index], outputPath)
                || PathsEqual(arguments[index], plannedOutputPath))
            {
                return index;
            }
        }

        return -1;
    }

    private static bool IsInputArgument(IReadOnlyList<string> arguments, int index)
        => index > 0 && string.Equals(arguments[index - 1], "-i", StringComparison.Ordinal);

    private static long? CommitOutput(OutputPlan plan)
    {
        if (!PathsEqual(plan.TemporaryPath, plan.OutputPath))
        {
            if (!File.Exists(plan.TemporaryPath))
            {
                throw new IOException("ffmpeg completed but produced no output file.");
            }

            if (plan.Action == OutputPlanAction.Overwrite)
            {
                File.Move(plan.TemporaryPath, plan.OutputPath, overwrite: true);
            }
            else
            {
                File.Move(plan.TemporaryPath, plan.OutputPath);
            }
        }

        return File.Exists(plan.OutputPath) ? new FileInfo(plan.OutputPath).Length : null;
    }

    private static void DeleteTemporary(OutputPlan plan)
    {
        if (PathsEqual(plan.TemporaryPath, plan.OutputPath))
        {
            return;
        }

        try
        {
            if (File.Exists(plan.TemporaryPath))
            {
                File.Delete(plan.TemporaryPath);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool PathsEqual(string left, string right)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(left, right, comparison))
        {
            return true;
        }

        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // An argument such as "-c:v" is not a path; it simply cannot match an output path.
            return false;
        }
    }

    private void Publish(JobProgress progress)
        => NotifySink(() => _progressSink.Report(progress));

    internal static void CancelSafely(CancellationTokenSource? cancellation)
    {
        if (cancellation is null)
        {
            return;
        }

        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // A retried job already replaced and disposed this source; the request is stale.
        }
    }

    private static void NotifySink(Action action)
    {
        try
        {
            action();
        }
        catch (Exception)
        {
            // A faulty progress consumer must never abort job execution.
        }
    }
}
