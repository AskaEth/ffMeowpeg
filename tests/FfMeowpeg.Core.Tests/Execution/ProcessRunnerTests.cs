using System.Collections.Concurrent;
using System.Text;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Execution;

namespace FfMeowpeg.Core.Tests.Execution;

public sealed class ProcessRunnerTests
{
    private readonly ProcessRunner _runner = new();

    [Fact]
    public async Task RunAsync_ReturnsZeroExitAndStandardOutput()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var lines = new CollectingProgress();
        var result = await _runner.RunAsync(
            new ProcessRunRequest("cmd.exe", ["/c", "echo hello world"]),
            lines);

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("hello world", result.StandardOutput);
        Assert.False(result.WasCanceled);
        Assert.Contains(lines.Lines, line => line.Stream == ProcessStream.StandardOutput && line.Text.Contains("hello world"));
    }

    [Fact]
    public async Task RunAsync_ReturnsNonZeroExitCode()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var result = await _runner.RunAsync(new ProcessRunRequest("cmd.exe", ["/c", "exit 3"]));

        Assert.False(result.Succeeded);
        Assert.Equal(3, result.ExitCode);
        Assert.False(result.WasCanceled);
    }

    [Fact]
    public async Task RunAsync_CapturesStandardError()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var result = await _runner.RunAsync(
            new ProcessRunRequest("cmd.exe", ["/c", "echo broken 1>&2"]));

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("broken", result.StandardError);
        Assert.DoesNotContain("broken", result.StandardOutput);
    }

    [Fact]
    public async Task RunAsync_KillsProcessWhenCanceled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var result = await _runner.RunAsync(
            new ProcessRunRequest("cmd.exe", ["/c", "ping -n 30 127.0.0.1"]),
            progress: null,
            cancellationToken: cancellation.Token);

        Assert.True(result.WasCanceled);
        Assert.False(result.Succeeded);
        Assert.True(result.Duration < TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task RunAsync_CancelCompletesWithoutThrowing()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var run = _runner.RunAsync(
            new ProcessRunRequest("cmd.exe", ["/c", "ping -n 60 127.0.0.1"]),
            progress: null,
            cancellationToken: cancellation.Token);

        var completed = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(20)));

        Assert.Same(run, completed);
        var result = await run;
        Assert.True(result.WasCanceled);
        Assert.True(result.Duration < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task RunAsync_UsesWorkingDirectoryAndEnvironment()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var workingDirectory = Path.Combine(Path.GetTempPath(), "ffmeowpeg-runner-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workingDirectory);
        try
        {
            var result = await _runner.RunAsync(new ProcessRunRequest(
                "cmd.exe",
                ["/c", "echo %FFMEOWPEG_TEST% & cd"],
                workingDirectory,
                new Dictionary<string, string> { ["FFMEOWPEG_TEST"] = "pipeline" }));

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("pipeline", result.StandardOutput);
            Assert.Contains(workingDirectory, result.StandardOutput, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(workingDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_DrainsLargeOutputWithoutDeadlock()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var path = Path.Combine(Path.GetTempPath(), "ffmeowpeg-lines-" + Guid.NewGuid().ToString("N") + ".txt");
        var content = new StringBuilder();
        for (var index = 1; index <= 5000; index++)
        {
            content.Append("line-").Append(index).Append('\n');
        }

        await File.WriteAllTextAsync(path, content.ToString());
        try
        {
            var result = await _runner.RunAsync(new ProcessRunRequest("cmd.exe", ["/c", "type", path]));

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("line-1\n", result.StandardOutput);
            Assert.Contains("line-5000", result.StandardOutput);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task RunAsync_DecodesUtf8ChildOutputOnBothStreams()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Left unset, .NET decodes redirected output with the console code page (936 on the
        // build machine). Reading these UTF-8 bytes as GBK produces mojibake, and inside JSON a
        // misread escape becomes invalid; the assertions fail without the explicit encoding.
        const string text = @"视频资料\天港2026\C2137.MP4 — 中文路径";
        var path = Path.Combine(Path.GetTempPath(), "ffmeowpeg-utf8-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(path, text + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        try
        {
            var lines = new CollectingProgress();
            var stdout = await _runner.RunAsync(new ProcessRunRequest("cmd.exe", ["/c", "type", path]), lines);
            var stderr = await _runner.RunAsync(new ProcessRunRequest("cmd.exe", ["/c", "type", path, "1>&2"]));

            Assert.Equal(0, stdout.ExitCode);
            Assert.Contains(text, stdout.StandardOutput);
            Assert.False(stdout.StandardOutput.Contains('\uFFFD'));
            Assert.Contains(lines.Lines, line => line.Stream == ProcessStream.StandardOutput && line.Text.Contains(text));

            Assert.Equal(0, stderr.ExitCode);
            Assert.Contains(text, stderr.StandardError);
            Assert.False(stderr.StandardError.Contains('\uFFFD'));
            Assert.DoesNotContain(text, stderr.StandardOutput);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class CollectingProgress : IProgress<ProcessOutputLine>
    {
        public ConcurrentQueue<ProcessOutputLine> Lines { get; } = new();

        public void Report(ProcessOutputLine value) => Lines.Enqueue(value);
    }
}
