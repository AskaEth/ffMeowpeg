using FfMeowpeg.Core.Execution;

namespace FfMeowpeg.Core.Tests.Execution;

public sealed class FfmpegArgumentsBuilderTests
{
    [Fact]
    public void Build_ProducesCompleteTranscodeArgv()
    {
        var arguments = FfmpegArgumentsBuilder.Create()
            .HideBanner()
            .NoStdin()
            .OverwriteOutput()
            .WithProgress()
            .AddInput(@"C:\Media\Input Clip.mkv", input => input
                .Seek(TimeSpan.FromSeconds(1.5))
                .Duration(TimeSpan.FromSeconds(30)))
            .AddOutput(@"C:\Media\Out\Input Clip (hevc).mp4", output => output
                .Map("0:v:0")
                .Map("0:a:0?")
                .VideoCodec("libx265")
                .Preset("medium")
                .Crf(24)
                .Profile("main10")
                .PixelFormat("yuv420p10le")
                .AudioCodec("aac")
                .AudioBitrate("192k")
                .VideoFilter("hqdn3d=2:1:2:2")
                .MovFlags("+faststart")
                .VideoTag("hvc1")
                .Metadata("title", "测试 编码"))
            .Build();

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-ss", "1.5", "-t", "30", "-i", @"C:\Media\Input Clip.mkv",
                "-map", "0:v:0", "-map", "0:a:0?", "-c:v", "libx265", "-preset", "medium",
                "-crf", "24", "-profile:v", "main10", "-pix_fmt", "yuv420p10le", "-c:a", "aac",
                "-b:a", "192k", "-vf", "hqdn3d=2:1:2:2", "-movflags", "+faststart", "-tag:v", "hvc1",
                "-metadata", "title=测试 编码", @"C:\Media\Out\Input Clip (hevc).mp4",
            },
            arguments);
    }

    [Fact]
    public void Build_KeepsPathsWithSpacesAndQuotesAsSingleElements()
    {
        const string input = "/tmp/My \"quoted\" clip.mkv";
        const string output = "/tmp/Out Dir/My \"quoted\" clip.mp4";
        const string filter = "subtitles='C\\:/Media/Sub Title.srt'";

        var arguments = FfmpegArgumentsBuilder.Create()
            .AddInput(input)
            .AddOutput(output, options => options.VideoFilter(filter))
            .Build();

        Assert.Equal(new[] { "-i", input, "-vf", filter, output }, arguments);
        Assert.DoesNotContain("/tmp/My", arguments);
        Assert.DoesNotContain("clip.mkv", arguments);
    }

    [Fact]
    public void Build_WithoutOptionsReturnsPlainInputAndOutput()
    {
        var arguments = FfmpegArgumentsBuilder.Create()
            .AddInput("in.mkv")
            .AddOutput("out.mp4")
            .Build();

        Assert.Equal(new[] { "-i", "in.mkv", "out.mp4" }, arguments);
    }

    [Fact]
    public void Build_ReturnsSnapshotThatLaterChangesDoNotMutate()
    {
        var builder = FfmpegArgumentsBuilder.Create().HideBanner();
        var first = builder.Build();
        builder.AddInput("late.mkv");

        Assert.Single(first);
        Assert.Equal(new[] { "-hide_banner", "-i", "late.mkv" }, builder.Build());
    }

    [Fact]
    public void AddOption_RejectsOptionsWithoutDash()
    {
        var builder = FfmpegArgumentsBuilder.Create();

        Assert.Throws<ArgumentException>(() => builder.AddOption("c:v", "libx264"));
        Assert.Throws<ArgumentException>(() => builder.AddFlag("hide_banner"));
        Assert.Throws<ArgumentException>(() => builder.AddInput(string.Empty));
    }

    [Fact]
    public void WithProgress_RejectsNonPositiveStatsPeriod()
    {
        var builder = FfmpegArgumentsBuilder.Create();

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.WithProgress(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.WithProgress(double.NaN));
    }

    [Fact]
    public void InputOptions_RejectInvalidTimeSpans()
    {
        var builder = FfmpegArgumentsBuilder.Create();

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.AddInput("in.mkv", input => input.Seek(TimeSpan.FromSeconds(-1))));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.AddInput("in.mkv", input => input.Duration(TimeSpan.Zero)));
    }
}
