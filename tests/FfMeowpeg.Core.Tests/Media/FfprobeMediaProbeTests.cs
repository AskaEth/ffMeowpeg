using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Jobs;
using FfMeowpeg.Core.Media;
using FfMeowpeg.Core.Tests.Execution;
using FfMeowpeg.Core.Tests.Jobs;

namespace FfMeowpeg.Core.Tests.Media;

public sealed class FfprobeMediaProbeTests
{
    [Fact]
    public async Task ProbeAsync_RunsFfprobeWithJsonFlagsAndParsesOutput()
    {
        var runner = new StubProcessRunner((_, _) => StubProcessRunner.Success(MediaSamples.EightBitMp4));
        var probe = new FfprobeMediaProbe(runner, @"C:\tools\ffprobe.exe");

        var info = await probe.ProbeAsync(@"C:\media\My Clip.mp4");

        var request = Assert.Single(runner.Requests);
        Assert.Equal(@"C:\tools\ffprobe.exe", request.FileName);
        Assert.Equal(
            new[]
            {
                "-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_error",
                "-i", @"C:\media\My Clip.mp4",
            },
            request.Arguments);
        Assert.Equal(@"C:\media\My Clip.mp4", info.Path);
        Assert.Equal(
            new[] { MediaStreamKind.Video, MediaStreamKind.Audio },
            info.Streams!.Select(stream => stream.Kind));
    }

    [Fact]
    public async Task ProbeAsync_ParsesJsonWhenFfprobeExitsNonZero()
    {
        using var directory = new TempDirectory();
        var runner = new StubProcessRunner((_, _) => new ProcessRunResult(
            1,
            MediaSamples.TruncatedMp4,
            "[mov,mp4,m4a,3gp,3g2,mj2 @ 0x1] moov atom not found\n",
            TimeSpan.Zero));
        var probe = new FfprobeMediaProbe(runner, "ffprobe", CreateSink(directory));

        var info = await probe.ProbeAsync("trunc.mp4");

        Assert.Equal("mov,mp4,m4a,3gp,3g2,mj2", info.FormatName);
        Assert.Equal(TimeSpan.FromSeconds(2), info.Duration);
        Assert.Equal(MediaStreamKind.Video, Assert.Single(info.Streams!).Kind);
    }

    [Fact]
    public async Task ProbeAsync_AcceptsAudioDocumentWithoutVideoStream()
    {
        using var directory = new TempDirectory();
        var logDirectory = directory.Combine("logs");
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(0, MediaSamples.AudioOnlyMp3, string.Empty, TimeSpan.Zero));
        var probe = new FfprobeMediaProbe(runner, "ffprobe", CreateSink(directory));

        var info = await probe.ProbeAsync("song.mp3");

        Assert.Equal("mp3", info.FormatName);
        Assert.Equal(TimeSpan.FromSeconds(3), info.Duration);
        Assert.Equal(MediaStreamKind.Audio, Assert.Single(info.Streams!).Kind);
        Assert.False(System.IO.Directory.Exists(logDirectory));
    }

    [Fact]
    public async Task ProbeAsync_AcceptsSubtitleDocumentWithoutVideoStream()
    {
        using var directory = new TempDirectory();
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(0, MediaSamples.SubtitleSrt, string.Empty, TimeSpan.Zero));
        var probe = new FfprobeMediaProbe(runner, "ffprobe", CreateSink(directory));

        var info = await probe.ProbeAsync("sub.srt");

        Assert.Equal("srt", info.FormatName);
        Assert.Equal(MediaStreamKind.Subtitle, Assert.Single(info.Streams!).Kind);
    }

    [Fact]
    public async Task ProbeAsync_ReturnsErrorOnlyDocumentWithoutThrowing()
    {
        using var directory = new TempDirectory();
        var runner = new StubProcessRunner((_, _) => new ProcessRunResult(
            1,
            """{ "error": { "code": -1094995529, "string": "Invalid data found when processing input" } }""",
            "moov atom not found\n",
            TimeSpan.Zero));
        var probe = new FfprobeMediaProbe(runner, "ffprobe", CreateSink(directory));

        var info = await probe.ProbeAsync("trunc.mp4");

        Assert.Null(info.Streams);
        Assert.Equal("unknown", info.FormatName);
    }

    [Fact]
    public async Task ProbeAsync_WritesProbeLogForSuccessWithStderrDiagnostics()
    {
        using var directory = new TempDirectory();
        var logDirectory = directory.Combine("logs");
        var runner = new StubProcessRunner((_, _) => new ProcessRunResult(
            0,
            MediaSamples.TruncatedMp4,
            "[mov,mp4,m4a,3gp,3g2,mj2 @ 0x1] stream 0, offset 0x1029d: partial file\n",
            TimeSpan.Zero));
        var probe = new FfprobeMediaProbe(runner, "ffprobe", CreateSink(directory));

        await probe.ProbeAsync("partial.mp4");

        var logPath = Assert.Single(System.IO.Directory.GetFiles(logDirectory, "probe-*.log"));
        var log = File.ReadAllText(logPath);
        Assert.Contains("state: parsed with diagnostics", log);
        Assert.Contains("partial file", log);
    }

    [Fact]
    public async Task ProbeAsync_ThrowsWithTranslatedMessageAndLogPathWhenStdoutIsEmpty()
    {
        using var directory = new TempDirectory();
        var logDirectory = directory.Combine("logs");
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(1, string.Empty, @"C:\media\Missing.mp4: No such file or directory", TimeSpan.Zero));
        var probe = new FfprobeMediaProbe(runner, "ffprobe", CreateSink(directory));

        var exception = await Assert.ThrowsAsync<MediaProbeException>(
            () => probe.ProbeAsync(@"C:\media\Missing.mp4"));

        Assert.Contains("no JSON", exception.Message);
        Assert.Contains("No such file or directory", exception.StandardError);
        // The actionable reason must come before the log path.
        Assert.True(
            exception.Message.IndexOf("no JSON", StringComparison.Ordinal)
            < exception.Message.IndexOf("完整日志", StringComparison.Ordinal));
        Assert.NotNull(exception.LogPath);
        Assert.True(File.Exists(exception.LogPath));
        Assert.Contains(Path.GetFileName(exception.LogPath!), exception.Message);
        var log = File.ReadAllText(exception.LogPath!);
        Assert.Contains("stdout empty", log);
        Assert.Contains("No such file or directory", log);
        Assert.Single(System.IO.Directory.GetFiles(logDirectory, "probe-*.log"));
    }

    [Fact]
    public async Task ProbeAsync_ThrowsWhenJsonIsUnreadable()
    {
        using var directory = new TempDirectory();
        var runner = new StubProcessRunner((_, _) => StubProcessRunner.Success("not json at all"));
        var probe = new FfprobeMediaProbe(runner, "ffprobe", CreateSink(directory));

        var exception = await Assert.ThrowsAsync<MediaProbeException>(() => probe.ProbeAsync("clip.mp4"));

        Assert.Contains("unreadable JSON", exception.Message);
        Assert.Null(exception.InnerException);
    }

    [Fact]
    public async Task ProbeAsync_KeepsTranslatedMessageWhenTheLogCannotBeWritten()
    {
        using var directory = new TempDirectory();
        var blocked = directory.Combine("blocked");
        await File.WriteAllTextAsync(blocked, "not a directory");
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(1, string.Empty, "moov atom not found\n", TimeSpan.Zero));
        var probe = new FfprobeMediaProbe(
            runner,
            "ffprobe",
            new JobLogSink(new JobLogOptions { Directory = blocked }));

        var exception = await Assert.ThrowsAsync<MediaProbeException>(() => probe.ProbeAsync("trunc.mp4"));

        Assert.Null(exception.LogPath);
        Assert.Contains("视频索引缺失", exception.Message);
        Assert.DoesNotContain("完整日志", exception.Message);
    }

    [Fact]
    public async Task ProbeAsync_ReportsCancellation()
    {
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(-1, string.Empty, string.Empty, TimeSpan.FromMilliseconds(1), WasCanceled: true));
        var probe = new FfprobeMediaProbe(runner);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.ProbeAsync("clip.mp4"));
    }

    [Fact]
    public async Task ProbeAsync_RejectsEmptyPath()
    {
        var runner = new StubProcessRunner((_, _) => StubProcessRunner.Success("{}"));
        var probe = new FfprobeMediaProbe(runner);

        await Assert.ThrowsAsync<ArgumentException>(() => probe.ProbeAsync(" "));
        Assert.Empty(runner.Requests);
    }

    private static JobLogSink CreateSink(TempDirectory directory) =>
        new(new JobLogOptions { Directory = directory.Combine("logs") });
}

/// <summary>
/// The video page owns the "a video job needs a video stream" rule; the shared probe must stay generic.
/// </summary>
public sealed class VideoMediaProbeTests
{
    [Fact]
    public async Task VideoProbe_RejectsAudioWithAttachedCoverArt()
    {
        using var directory = new TempDirectory();
        const string json = """
            { "streams": [
                { "codec_type": "audio", "codec_name": "mp3" },
                { "codec_type": "video", "codec_name": "mjpeg", "disposition": { "attached_pic": 1 } }
            ] }
            """;
        var runner = new StubProcessRunner((_, _) => StubProcessRunner.Success(json));
        var probe = new VideoMediaProbe(runner, "ffprobe", CreateSink(directory));

        var failure = await Assert.ThrowsAsync<MediaProbeException>(() => probe.ProbeAsync("cover.mp4"));

        Assert.Contains("未找到视频流", failure.Message);
    }

    [Fact]
    public async Task VideoProbe_ReturnsDocumentWithVideoStream()
    {
        using var directory = new TempDirectory();
        var runner = new StubProcessRunner((_, _) => StubProcessRunner.Success(MediaSamples.EightBitMp4));
        var probe = new VideoMediaProbe(runner, "ffprobe", CreateSink(directory));

        var info = await probe.ProbeAsync("clip.mp4");

        Assert.Contains(info.Streams!, stream => stream.Kind == MediaStreamKind.Video);
    }

    [Fact]
    public async Task VideoProbe_ThrowsExplicitMessageForAudioDocument()
    {
        using var directory = new TempDirectory();
        var logDirectory = directory.Combine("logs");
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(0, MediaSamples.AudioOnlyMp3, string.Empty, TimeSpan.Zero));
        var probe = new VideoMediaProbe(runner, "ffprobe", CreateSink(directory));

        var exception = await Assert.ThrowsAsync<MediaProbeException>(() => probe.ProbeAsync("song.mp3"));

        Assert.Contains("未找到视频流", exception.Message);
        Assert.Contains("音频文件或容器信息不完整", exception.Message);
        Assert.NotNull(exception.LogPath);
        Assert.Contains(Path.GetFileName(exception.LogPath!), exception.Message);
        var log = File.ReadAllText(exception.LogPath!);
        Assert.Contains("no video stream", log);
        Assert.Single(System.IO.Directory.GetFiles(logDirectory, "probe-*.log"));
    }

    [Fact]
    public async Task VideoProbe_ReportsTheVideoIndexProblemForAnErrorOnlyDocument()
    {
        using var directory = new TempDirectory();
        var runner = new StubProcessRunner((_, _) => new ProcessRunResult(
            1,
            """{ "error": { "code": -1094995529, "string": "Invalid data found when processing input" } }""",
            "moov atom not found\n",
            TimeSpan.Zero));
        var probe = new VideoMediaProbe(runner, "ffprobe", CreateSink(directory));

        var exception = await Assert.ThrowsAsync<MediaProbeException>(() => probe.ProbeAsync("trunc.mp4"));

        Assert.Contains("未找到视频流", exception.Message);
        Assert.Contains("视频索引缺失", exception.Message);
        Assert.Contains(Path.GetFileName(exception.LogPath!), exception.Message);
    }

    private static JobLogSink CreateSink(TempDirectory directory) =>
        new(new JobLogOptions { Directory = directory.Combine("logs") });
}
