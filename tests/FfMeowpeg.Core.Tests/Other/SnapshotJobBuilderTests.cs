using FfMeowpeg.Core.Other;

namespace FfMeowpeg.Core.Tests.Other;

public sealed class SnapshotJobBuilderTests
{
    private readonly SnapshotJobBuilder builder = new();

    [Fact]
    public void Build_SkipsCoverArtAndUsesLiteralSingleImageOutput()
    {
        var settings = new SnapshotSettings(TimeSpan.Zero);
        var plan = builder.Build("video without extension", "still 100%.png", settings);
        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-abort_on", "empty_output", "-i", "video without extension",
                "-map", "0:V:0", "-frames:v", "1", "-c:v", "png",
                "-f", "image2", "-update", "1", "still 100%.png",
            },
            plan.Arguments);
        Assert.Equal(plan.OutputPath, plan.Arguments[^1]);
    }

    [Fact]
    public void Build_SeeksBeforeInputAndPreservesAspectRatio()
    {
        var settings = new SnapshotSettings(TimeSpan.FromMilliseconds(97506125), SnapshotFormat.Jpeg, 1280);
        Assert.Equal("_frame_27-05-06.125", settings.FileSuffix);
        var output = "片段" + settings.FileSuffix + settings.Extension;
        var arguments = builder.Build("source.camera", output, settings).Arguments.ToArray();
        Assert.Equal("97506.125", arguments[Array.IndexOf(arguments, "-ss") + 1]);
        Assert.True(Array.IndexOf(arguments, "-ss") < Array.IndexOf(arguments, "-i"));
        Assert.Equal("scale=1280:-1:flags=lanczos", arguments[Array.IndexOf(arguments, "-vf") + 1]);
        Assert.Equal("mjpeg", arguments[Array.IndexOf(arguments, "-c:v") + 1]);
        Assert.Equal(output, arguments[^1]);
    }

    [Theory]
    [InlineData(-1, 80)]
    [InlineData(0, 0)]
    [InlineData(0, -1)]
    [InlineData(0, 16385)]
    public void Build_RejectsInvalidOptions(int seconds, int width)
    {
        var settings = new SnapshotSettings(TimeSpan.FromSeconds(seconds), Width: width);
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Build("clip.mp4", "out.png", settings));
    }

    [Fact]
    public void Build_RejectsWrongFileType()
    {
        Assert.Throws<ArgumentException>(() =>
            builder.Build("clip.mp4", "out.jpg", new SnapshotSettings(TimeSpan.Zero)));
    }
}
