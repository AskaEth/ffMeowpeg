using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Inspector;
using FfMeowpeg.Core.Jobs;
using FfMeowpeg.Core.Tests.Execution;
using FfMeowpeg.Core.Tests.Jobs;

namespace FfMeowpeg.Core.Tests.Inspector;

public sealed class FfprobeInspectionServiceTests
{
    [Fact]
    public async Task InspectAsync_RunsInspectorFlagSetAndParsesOutput()
    {
        var runner = new StubProcessRunner((_, _) => StubProcessRunner.Success(InspectionSamples.TenBitHdrVideo));
        var service = new FfprobeInspectionService(runner, @"C:\tools\ffprobe.exe");

        var result = await service.InspectAsync(@"C:\media\sample10bit.mp4");

        var request = Assert.Single(runner.Requests);
        Assert.Equal(@"C:\tools\ffprobe.exe", request.FileName);
        Assert.Equal(
            new[]
            {
                "-v", "error", "-print_format", "json", "-show_format", "-show_streams",
                "-show_chapters", "-show_programs", "-show_error", "-i", @"C:\media\sample10bit.mp4",
            },
            request.Arguments);
        Assert.Equal(@"C:\media\sample10bit.mp4", result.Path);
        Assert.Equal(TimeSpan.FromMilliseconds(10), result.ProbeDuration);
        Assert.Equal("Main 10", Assert.Single(result.Streams).Profile);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public async Task InspectAsync_ParsesJsonWhenFfprobeExitsNonZeroAndSurfacesDiagnostics()
    {
        using var directory = new TempDirectory();
        var logDirectory = directory.Combine("logs");
        var sink = new JobLogSink(new JobLogOptions { Directory = logDirectory });
        var runner = new StubProcessRunner((_, _) => new ProcessRunResult(
            1,
            InspectionSamples.TruncatedMp4,
            InspectionSamples.TruncatedMp4StandardError,
            TimeSpan.Zero));
        var service = new FfprobeInspectionService(runner, "ffprobe", sink);

        var result = await service.InspectAsync("trunc.mp4");

        Assert.Equal("mov,mp4,m4a,3gp,3g2,mj2", result.Format.FormatName);
        Assert.Equal(TimeSpan.FromSeconds(2), result.Format.Duration);
        Assert.Equal(1, result.VideoStreamCount);
        var stream = Assert.Single(result.Streams);
        Assert.Equal(MediaStreamKind.Video, stream.Kind);

        Assert.Contains(result.Diagnostics, text => text.Contains("-1094995529"));
        Assert.Contains(result.Diagnostics, text => text.Contains("moov atom not found"));
        Assert.Contains(result.Diagnostics, text => text.Contains("视频索引缺失"));
        Assert.Contains(result.Diagnostics, text => text.Contains("Invalid data found"));

        var logPath = Assert.Single(System.IO.Directory.GetFiles(logDirectory, "*.log"));
        Assert.StartsWith("probe-", Path.GetFileName(logPath));
        var log = File.ReadAllText(logPath);
        Assert.Contains("state: parsed with diagnostics", log);
        Assert.Contains("-show_format", log); // the full argv
        Assert.Contains("Invalid data found when processing input", log); // stdout
        Assert.Contains("moov atom not found", log); // stderr
    }

    [Fact]
    public async Task InspectAsync_SuccessWithStderrWarningAlsoWritesAProbeLog()
    {
        using var directory = new TempDirectory();
        var logDirectory = directory.Combine("logs");
        var sink = new JobLogSink(new JobLogOptions { Directory = logDirectory });
        var runner = new StubProcessRunner((_, _) => new ProcessRunResult(
            0,
            InspectionSamples.TruncatedMp4,
            "[mov,mp4,m4a,3gp,3g2,mj2 @ 0x1] stream 0, offset 0x1029d: partial file\n",
            TimeSpan.Zero));
        var service = new FfprobeInspectionService(runner, "ffprobe", sink);

        var result = await service.InspectAsync("partial.mp4");

        Assert.Contains(result.Diagnostics, text => text.Contains("partial file"));
        var logPath = Assert.Single(System.IO.Directory.GetFiles(logDirectory, "*.log"));
        Assert.StartsWith("probe-", Path.GetFileName(logPath));
        Assert.Contains("state: parsed with diagnostics", File.ReadAllText(logPath));
    }

    [Fact]
    public async Task InspectAsync_ThrowsWithTranslatedMessageAndLogPathWhenNonZeroExitHasNoStdout()
    {
        using var directory = new TempDirectory();
        var sink = new JobLogSink(new JobLogOptions { Directory = directory.Combine("logs") });
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(1, string.Empty, InspectionSamples.TruncatedMp4StandardError, TimeSpan.Zero));
        var service = new FfprobeInspectionService(runner, "ffprobe", sink);

        var exception = await Assert.ThrowsAsync<FileInspectionException>(
            () => service.InspectAsync("trunc.mp4"));

        Assert.Contains("no JSON", exception.Message);
        Assert.Contains("视频索引缺失", exception.Message);
        // The actionable reason must come before the log path.
        Assert.True(
            exception.Message.IndexOf("no JSON", StringComparison.Ordinal)
            < exception.Message.IndexOf("完整日志", StringComparison.Ordinal));
        Assert.NotNull(exception.LogPath);
        Assert.True(File.Exists(exception.LogPath));
        Assert.StartsWith("probe-", Path.GetFileName(exception.LogPath!));
        Assert.Contains(Path.GetFileName(exception.LogPath!), exception.Message);
        var log = File.ReadAllText(exception.LogPath!);
        Assert.Contains("stdout empty", log);
        Assert.Contains("stdout (0 chars)", log);
        Assert.Contains("moov atom not found", log);
    }

    [Fact]
    public async Task InspectAsync_KeepsTranslatedMessageWhenTheLogCannotBeWritten()
    {
        using var directory = new TempDirectory();
        var blocked = directory.Combine("blocked");
        await File.WriteAllTextAsync(blocked, "not a directory");
        var sink = new JobLogSink(new JobLogOptions { Directory = blocked });
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(1, string.Empty, "moov atom not found\n", TimeSpan.Zero));
        var service = new FfprobeInspectionService(runner, "ffprobe", sink);

        var exception = await Assert.ThrowsAsync<FileInspectionException>(
            () => service.InspectAsync("trunc.mp4"));

        Assert.Null(exception.LogPath);
        Assert.Contains("视频索引缺失", exception.Message);
        Assert.DoesNotContain("完整日志", exception.Message);
    }

    [Fact]
    public async Task InspectAsync_ThrowsWhenFfprobeProducesNoJson()
    {
        using var directory = new TempDirectory();
        var sink = new JobLogSink(new JobLogOptions { Directory = directory.Combine("logs") });
        var runner = new StubProcessRunner((_, _) => StubProcessRunner.Success("   "));
        var service = new FfprobeInspectionService(runner, "ffprobe", sink);

        var exception = await Assert.ThrowsAsync<FileInspectionException>(() => service.InspectAsync("clip.mp4"));

        Assert.Contains("no JSON", exception.Message);
    }

    [Fact]
    public async Task InspectAsync_ThrowsWhenJsonIsUnreadable()
    {
        using var directory = new TempDirectory();
        var sink = new JobLogSink(new JobLogOptions { Directory = directory.Combine("logs") });
        var runner = new StubProcessRunner((_, _) => StubProcessRunner.Success("not json at all"));
        var service = new FfprobeInspectionService(runner, "ffprobe", sink);

        var exception = await Assert.ThrowsAsync<FileInspectionException>(() => service.InspectAsync("clip.mp4"));

        Assert.Contains("unreadable JSON", exception.Message);
        Assert.Null(exception.InnerException);
    }

    [Fact]
    public async Task InspectAsync_ThrowsWhenJsonRootIsNotAnObject()
    {
        using var directory = new TempDirectory();
        var sink = new JobLogSink(new JobLogOptions { Directory = directory.Combine("logs") });
        var runner = new StubProcessRunner((_, _) => StubProcessRunner.Success("[]"));
        var service = new FfprobeInspectionService(runner, "ffprobe", sink);

        var exception = await Assert.ThrowsAsync<FileInspectionException>(() => service.InspectAsync("clip.mp4"));

        Assert.Contains("unreadable JSON", exception.Message);
    }

    [Fact]
    public async Task InspectAsync_ReportsCancellation()
    {
        var runner = new StubProcessRunner((_, _) => new ProcessRunResult(
            -1,
            string.Empty,
            string.Empty,
            TimeSpan.FromMilliseconds(1),
            WasCanceled: true));
        var service = new FfprobeInspectionService(runner);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.InspectAsync("clip.mp4"));
    }

    [Fact]
    public async Task InspectAsync_RejectsEmptyPath()
    {
        var runner = new StubProcessRunner((_, _) => StubProcessRunner.Success("{}"));
        var service = new FfprobeInspectionService(runner);

        await Assert.ThrowsAsync<ArgumentException>(() => service.InspectAsync(" "));
        Assert.Empty(runner.Requests);
    }

    [Fact]
    public async Task InspectAsync_ResolvesExecutableForEveryCall()
    {
        var paths = new Queue<string>([@"C:\tools\ffprobe-a.exe", @"C:\tools\ffprobe-b.exe"]);
        var runner = new StubProcessRunner((_, _) => StubProcessRunner.Success(InspectionSamples.SubtitleSrt));
        var service = new FfprobeInspectionService(runner, () => paths.Dequeue());

        await service.InspectAsync("first.srt");
        await service.InspectAsync("second.srt");

        Assert.Equal(
            new[] { @"C:\tools\ffprobe-a.exe", @"C:\tools\ffprobe-b.exe" },
            runner.Requests.Select(request => request.FileName));
    }

    [Fact]
    public async Task InspectAsync_RejectsUnconfiguredExecutable()
    {
        var runner = new StubProcessRunner((_, _) => StubProcessRunner.Success("{}"));
        var service = new FfprobeInspectionService(runner, () => " ");

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.InspectAsync("clip.mp4"));
        Assert.Empty(runner.Requests);
    }
}
