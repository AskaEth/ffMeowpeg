using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Tests.SmokeSupport;

/// <summary>
/// Delegates to the production runner and keeps every request, so the queue case can assert on the argv
/// ffmpeg actually received.
/// </summary>
public sealed class RecordingProcessRunner : IProcessRunner
{
    private readonly IProcessRunner _inner;
    private readonly object _gate = new();
    private readonly List<ProcessRunRequest> _requests = [];

    public RecordingProcessRunner(IProcessRunner inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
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

        return _inner.RunAsync(request, progress, cancellationToken);
    }
}
