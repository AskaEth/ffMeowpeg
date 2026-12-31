using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Video;

namespace FfMeowpeg.Core.Tests.Video;

public sealed class VideoSizeBudgetTests
{
    private static readonly MediaInfo Clip = new("test.mkv", "matroska", Duration: TimeSpan.FromMinutes(1),
        Streams: [new(0, MediaStreamKind.Video, "h264"), new(1, MediaStreamKind.Audio, "aac")]);
    private static readonly VideoSettings Target = new()
    {
        Encoder = VideoEncoder.LibX264,
        TargetSizeMb = 25,
        Audio = VideoAudioMode.Aac128,
    };

    [Fact]
    public void TargetSize_ReservesAudioAndOverheadForEachClip()
    {
        Assert.Equal(3072, VideoSizeBudget.CalculateKbps(Target, Clip));
        Assert.Equal(1472, VideoSizeBudget.CalculateKbps(Target, Clip with { Duration = TimeSpan.FromMinutes(2) }));
        Assert.Equal(3200, VideoSizeBudget.CalculateKbps(Target with { Audio = VideoAudioMode.Remove }, Clip));
        Assert.Equal(3200, VideoSizeBudget.CalculateKbps(Target, Clip with { Streams = [Clip.Streams![0]] }));
        Assert.Equal(3008, VideoSizeBudget.CalculateKbps(Target with { Audio = VideoAudioMode.Aac192 }, Clip));
    }

    [Fact]
    public void TargetSize_UsesOnlyAverageBitrateAndDoesNotChangeRegularQualityMode()
    {
        var arguments = VideoJobBuilder.Build(Clip.Path, "out.mp4", Target, Clip).ToList();
        Assert.Contains("-b:v", arguments);
        Assert.Equal("3072k", arguments[arguments.IndexOf("-b:v") + 1]);
        Assert.Equal("128k", arguments[arguments.IndexOf("-b:a") + 1]);
        Assert.DoesNotContain("-crf", arguments);

        var regular = VideoJobBuilder.Build(Clip.Path, "out.mp4", Target with { TargetSizeMb = null }, Clip);
        Assert.Contains("-crf", regular);
        Assert.DoesNotContain("-b:v", regular);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(double.PositiveInfinity)]
    public void TargetSize_RejectsInvalidOrInfeasibleBudgets(double size)
    {
        Assert.Throws<VideoConfigurationException>(() =>
            VideoJobBuilder.Build(Clip.Path, "out.mp4", Target with { TargetSizeMb = size }, Clip));
    }

    [Fact]
    public void TargetSize_RejectsAmbiguousRateControlAndMissingDurations()
    {
        Assert.Throws<VideoConfigurationException>(() => VideoSizeBudget.CalculateKbps(Target, Clip with { Duration = null }));
        Assert.Throws<VideoConfigurationException>(() => VideoSizeBudget.CalculateKbps(Target, Clip with { Duration = TimeSpan.Zero }));
        Assert.Throws<VideoConfigurationException>(() => VideoSizeBudget.CalculateKbps(Target with { Encoder = VideoEncoder.LibX265 }, Clip));
        Assert.Throws<VideoConfigurationException>(() => VideoSizeBudget.CalculateKbps(Target with { Audio = VideoAudioMode.Copy }, Clip));
        Assert.Throws<VideoConfigurationException>(() => VideoSizeBudget.CalculateKbps(
            Target with { Advanced = new VideoAdvancedSettings { ExtraArguments = "-crf 28" } }, Clip));
    }

    [Fact]
    public void LimitLongEdge_RejectsConflictingSizeInputs()
    {
        var settings = new VideoSettings { MaxLongEdge = 1280, Width = 1024 };
        Assert.Throws<VideoConfigurationException>(() => VideoJobBuilder.Build(Clip.Path, "out.mp4", settings, Clip));
    }
}
