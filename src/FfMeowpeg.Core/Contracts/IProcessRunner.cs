namespace FfMeowpeg.Core.Contracts;

public enum ProcessStream
{
    StandardOutput,
    StandardError
}

public sealed record ProcessOutputLine(ProcessStream Stream, string Text);

public sealed record ProcessRunRequest(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? EnvironmentVariables = null);

public sealed record ProcessRunResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    TimeSpan Duration,
    bool WasCanceled = false)
{
    public bool Succeeded => ExitCode == 0 && !WasCanceled;
}

public interface IProcessRunner
{
    Task<ProcessRunResult> RunAsync(
        ProcessRunRequest request,
        IProgress<ProcessOutputLine>? progress = null,
        CancellationToken cancellationToken = default);
}
