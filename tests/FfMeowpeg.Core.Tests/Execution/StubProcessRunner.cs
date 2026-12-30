using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Tests.Execution;

internal sealed class StubProcessRunner : IProcessRunner
{
    private readonly Func<ProcessRunRequest, CancellationToken, ProcessRunResult> _handler;

    public StubProcessRunner(Func<ProcessRunRequest, CancellationToken, ProcessRunResult> handler) =>
        _handler = handler;

    public List<ProcessRunRequest> Requests { get; } = [];

    public Task<ProcessRunResult> RunAsync(
        ProcessRunRequest request,
        IProgress<ProcessOutputLine>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_handler(request, cancellationToken));
    }

    public static ProcessRunResult Success(string standardOutput) =>
        new(0, standardOutput, string.Empty, TimeSpan.FromMilliseconds(10));
}
