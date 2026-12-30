using FfMeowpeg.Core.Audio;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Jobs;
using FfMeowpeg.Core.Tests.Execution;
using FfMeowpeg.Core.Tests.Jobs;

namespace FfMeowpeg.Core.Tests.Audio;

public sealed class AudioSilenceDetectorTests
{
    private const string SilenceOutput = """
        [silencedetect @ 000001] silence_start: 12.5
        [silencedetect @ 000001] silence_end: 15 | silence_duration: 2.5
        [silencedetect @ 000001] silence_start: 40
        [silencedetect @ 000001] silence_end: 40.4 | silence_duration: 0.4
        [silencedetect @ 000001] silence_start: 88
        """;

    [Fact]
    public async Task AnalyzeAsync_NonZeroExitWithLogSinkTranslatesAndWritesLog()
    {
        using var directory = new TempDirectory();
        const string stderr = "[in#0 @ 0x1] Error opening input: No such file or directory";
        var sink = new JobLogSink(new JobLogOptions { Directory = directory.Combine("logs") });
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(-2, string.Empty, stderr, TimeSpan.Zero));
        var detector = new AudioSilenceDetector(runner, "ffmpeg.exe", sink);

        var analysis = await detector.AnalyzeAsync("missing.wav", new AudioSilenceOptions());

        Assert.False(analysis.Succeeded);
        Assert.Contains("找不到输入文件", analysis.Error!);
        Assert.Contains("完整日志：", analysis.Error!);
        Assert.DoesNotContain("No such file or directory", analysis.Error!);

        var logPath = Assert.Single(Directory.GetFiles(sink.Directory, "*.log"));
        var content = File.ReadAllText(logPath);
        Assert.Contains("No such file or directory", content);
        Assert.Contains("missing.wav", content);
    }

    [Fact]
    public void Parse_CollectsCompleteAndTrailingIntervals()
    {
        var analysis = AudioSilenceDetector.Parse(SilenceOutput);

        Assert.True(analysis.Succeeded);
        Assert.Equal(3, analysis.Intervals.Count);
        Assert.Equal(TimeSpan.FromSeconds(12.5), analysis.Intervals[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(15), analysis.Intervals[0].End);
        Assert.Null(analysis.Intervals[2].End);
    }

    [Fact]
    public void ComputeSplitPoints_UsesMidpointsOfLongEnoughSilences()
    {
        var analysis = AudioSilenceDetector.Parse(SilenceOutput);

        var points = analysis.ComputeSplitPoints(TimeSpan.FromSeconds(100), TimeSpan.FromSeconds(1));

        Assert.Equal(
            new[]
            {
                TimeSpan.FromSeconds(13.75),
                TimeSpan.FromSeconds(94),
            },
            points);
    }

    [Fact]
    public void ComputeSplitPoints_SkipsTrailingSilenceWithoutDuration()
    {
        var analysis = AudioSilenceDetector.Parse(SilenceOutput);

        var points = analysis.ComputeSplitPoints(null, TimeSpan.FromSeconds(1));

        Assert.Equal(new[] { TimeSpan.FromSeconds(13.75) }, points);
    }

    [Fact]
    public void BuildArguments_RequestsSilencedetectAgainstNullMuxer()
    {
        var detector = new AudioSilenceDetector(new StubProcessRunner((_, _) => StubProcessRunner.Success("")));

        var arguments = detector.BuildArguments(
            "in.wav",
            new AudioSilenceOptions(NoiseThresholdDb: -35, MinimumSilenceSeconds: 0.8));

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-i", "in.wav",
                "-af", "silencedetect=noise=-35dB:d=0.8", "-f", "null", "-",
            },
            arguments);
    }

    [Fact]
    public async Task AnalyzeAsync_ReturnsParsedIntervals()
    {
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(0, string.Empty, SilenceOutput, TimeSpan.Zero));
        var detector = new AudioSilenceDetector(runner, "ffmpeg.exe");

        var analysis = await detector.AnalyzeAsync("in.wav", new AudioSilenceOptions());

        Assert.Equal(3, analysis.Intervals.Count);
        Assert.Single(runner.Requests);
        Assert.Equal("ffmpeg.exe", runner.Requests[0].FileName);
    }

    [Fact]
    public async Task AnalyzeAsync_NonZeroExitReturnsError()
    {
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(-2, string.Empty, "No such file", TimeSpan.Zero));
        var detector = new AudioSilenceDetector(runner);

        var analysis = await detector.AnalyzeAsync("missing.wav", new AudioSilenceOptions());

        Assert.False(analysis.Succeeded);
        Assert.Contains("No such file", analysis.Error!);
    }
}
