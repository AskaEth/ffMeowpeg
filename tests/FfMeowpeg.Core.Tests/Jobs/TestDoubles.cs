using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Jobs;
using FfMeowpeg.Core.Output;

namespace FfMeowpeg.Core.Tests.Jobs;

internal sealed class FakeProcessRunner : IProcessRunner
{
    private readonly Func<ProcessRunRequest, IProgress<ProcessOutputLine>?, CancellationToken, Task<ProcessRunResult>> _handler;
    private readonly object _gate = new();
    private readonly List<ProcessRunRequest> _requests = new();

    public FakeProcessRunner(
        Func<ProcessRunRequest, IProgress<ProcessOutputLine>?, CancellationToken, Task<ProcessRunResult>> handler)
    {
        _handler = handler;
    }

    public int RequestCount
    {
        get
        {
            lock (_gate)
            {
                return _requests.Count;
            }
        }
    }

    public IReadOnlyList<ProcessRunRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return _requests.ToArray();
            }
        }
    }

    public Task<ProcessRunResult> RunAsync(
        ProcessRunRequest request,
        IProgress<ProcessOutputLine>? progress = null,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _requests.Add(request);
        }

        return _handler(request, progress, cancellationToken);
    }

    public static void WriteOutput(ProcessRunRequest request, string content = "encoded")
    {
        var path = request.Arguments[^1];
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, content);
    }
}

internal sealed class FakeOutputPlanner : IOutputPlanner
{
    private readonly object _gate = new();
    private readonly List<OutputPlanRequest> _requests = new();

    public Func<OutputPlanRequest, OutputPlan> Handler { get; set; } = CreatePlan;

    public IReadOnlyList<OutputPlanRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return _requests.ToArray();
            }
        }
    }

    public OutputPlan Plan(OutputPlanRequest request)
    {
        lock (_gate)
        {
            _requests.Add(request);
        }

        return Handler(request);
    }

    public static OutputPlan CreatePlan(OutputPlanRequest request)
    {
        var output = Path.Combine(request.OutputDirectory, request.FileNameTemplate + request.OutputExtension);
        var exists = File.Exists(output) && new FileInfo(output).Length > 0;
        var action = OutputPlanAction.Write;
        if (exists)
        {
            action = request.ConflictPolicy switch
            {
                OutputConflictPolicy.Skip => OutputPlanAction.Skip,
                OutputConflictPolicy.Overwrite => OutputPlanAction.Overwrite,
                OutputConflictPolicy.Rename => OutputPlanAction.Write,
                _ => throw new IOException("Output file already exists: " + output)
            };

            if (request.ConflictPolicy == OutputConflictPolicy.Rename)
            {
                output = Path.Combine(
                    request.OutputDirectory,
                    request.FileNameTemplate + " (1)" + request.OutputExtension);
            }
        }

        return new OutputPlan(output, OutputPlanner.GetTemporaryPath(output), action);
    }
}

internal sealed class FakeMediaProbe : IMediaProbe
{
    private readonly Dictionary<string, TimeSpan?> _durations = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly List<string> _probed = new();

    public Func<string, TimeSpan?>? Handler { get; set; }

    public IReadOnlyList<string> Probed
    {
        get
        {
            lock (_gate)
            {
                return _probed.ToArray();
            }
        }
    }

    public void SetDuration(string inputPath, TimeSpan? duration)
    {
        lock (_gate)
        {
            _durations[inputPath] = duration;
        }
    }

    public Task<MediaInfo> ProbeAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        TimeSpan? duration;
        lock (_gate)
        {
            _probed.Add(path);
            duration = Handler is not null
                ? Handler(path)
                : _durations.TryGetValue(path, out var value) ? value : null;
        }

        return Task.FromResult(new MediaInfo(path, "test", Duration: duration));
    }
}

internal sealed class FakeTimeProvider : TimeProvider
{
    private DateTimeOffset _now;

    public FakeTimeProvider(DateTimeOffset start)
    {
        _now = start;
    }

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan delta) => _now += delta;
}

internal sealed class GateTerminalReportSink : IProgressSink
{
    private readonly IProgressSink _inner;
    private int _gated;

    public GateTerminalReportSink(IProgressSink inner)
    {
        _inner = inner;
    }

    public TaskCompletionSource TerminalReportStarted { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource ReleaseTerminalReport { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void SetSlotCount(int slotCount) => _inner.SetSlotCount(slotCount);

    public void AddJob(Guid jobId, string fileName) => _inner.AddJob(jobId, fileName);

    public void AssignSlot(Guid jobId, int slotIndex) => _inner.AssignSlot(jobId, slotIndex);

    public void ReleaseSlot(Guid jobId) => _inner.ReleaseSlot(jobId);

    public void Report(JobProgress progress)
    {
        var terminal = progress.State
            is JobState.Completed or JobState.Failed or JobState.Cancelled or JobState.Skipped;
        if (terminal && Interlocked.Exchange(ref _gated, 1) == 0)
        {
            TerminalReportStarted.TrySetResult();
            ReleaseTerminalReport.Task.GetAwaiter().GetResult();
        }

        _inner.Report(progress);
    }
}

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Root = Path.Combine(Path.GetTempPath(), "ffmeowpeg-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string Combine(string name) => Path.Combine(Root, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal static class JobFactory
{
    public static JobDefinition Create(
        TempDirectory directory,
        string name,
        int priority = 0,
        params string[] extraArguments)
    {
        var input = directory.Combine(name + ".mp4");
        File.WriteAllText(input, "input");
        var output = directory.Combine(name + ".mkv");
        var arguments = new List<string> { "-i", input, "-c:v", "libx264" };
        arguments.AddRange(extraArguments);
        return new JobDefinition(MediaKind.Video, input, output, arguments, Priority: priority);
    }
}

internal static class ProgressWaiter
{
    public static async Task<JobProgress> WaitForStateAsync(
        IProgressAggregator aggregator,
        Guid jobId,
        JobState state,
        TimeSpan? timeout = null)
    {
        var completion = new TaskCompletionSource<JobProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<JobProgress> handler = (_, progress) =>
        {
            if (progress.JobId == jobId && progress.State == state)
            {
                completion.TrySetResult(progress);
            }
        };

        aggregator.JobProgressChanged += handler;
        try
        {
            var current = aggregator.GetJobProgress(jobId);
            if (current is not null && current.State == state)
            {
                return current;
            }

            return await completion.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(10));
        }
        finally
        {
            aggregator.JobProgressChanged -= handler;
        }
    }
}
