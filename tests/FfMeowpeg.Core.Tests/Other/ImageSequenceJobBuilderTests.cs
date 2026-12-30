using FfMeowpeg.Core.Other;

namespace FfMeowpeg.Core.Tests.Other;

public sealed class ImageSequenceJobBuilderTests
{
    [Fact]
    public void Build_ProducesImage2Argv()
    {
        var plan = new ImageSequenceJobBuilder().Build(
            @"C:\Frames\shot_%04d.png",
            @"C:\Out\clip.mp4",
            new ImageSequenceSettings { FrameRate = 24 });

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-f", "image2",
                "-framerate", "24",
                "-start_number", "0",
                "-i", @"C:\Frames\shot_%04d.png",
                "-c:v", "libx264",
                "-crf", "20",
                "-pix_fmt", "yuv420p",
                @"C:\Out\clip.mp4",
            },
            plan.Arguments);
    }

    [Fact]
    public void Build_EmitsStartNumberForASequenceStartingAt42()
    {
        Assert.True(ImageSequenceJobBuilder.TryCreatePattern(
            @"C:\Frames\shot_0042.png",
            out var pattern,
            out var startNumber));
        Assert.Equal(42, startNumber);

        var plan = new ImageSequenceJobBuilder().Build(
            pattern,
            @"C:\Out\clip.mp4",
            new ImageSequenceSettings { FrameRate = 24, StartNumber = startNumber });

        var arguments = plan.Arguments.ToArray();
        var startNumberIndex = Array.IndexOf(arguments, "-start_number");
        Assert.True(startNumberIndex > 0);
        Assert.Equal("42", arguments[startNumberIndex + 1]);
    }

    [Fact]
    public void Build_AddsVideoFilterAndCustomCodec()
    {
        var plan = new ImageSequenceJobBuilder().Build(
            "frames/%03d.jpg",
            "out.webm",
            new ImageSequenceSettings
            {
                FrameRate = 30,
                VideoCodec = "libvpx-vp9",
                Crf = 32,
                VideoFilter = "scale=1920:-2",
            });

        var arguments = plan.Arguments;
        Assert.Contains("libvpx-vp9", arguments);
        Assert.Contains("scale=1920:-2", arguments);
        Assert.Equal("out.webm", arguments[^1]);
    }

    [Theory]
    [InlineData(@"C:\Frames\shot_0042.png", @"C:\Frames\shot_%04d.png", 42)]
    [InlineData(@"C:\Frames\img_7.jpg", @"C:\Frames\img_%01d.jpg", 7)]
    [InlineData(@"C:\Frames\seq_0000.png", @"C:\Frames\seq_%04d.png", 0)]
    public void TryCreatePattern_ReplacesTrailingDigitsWithPrintfPlaceholder(
        string firstFrame,
        string expected,
        int expectedStartNumber)
    {
        Assert.True(ImageSequenceJobBuilder.TryCreatePattern(firstFrame, out var pattern, out var startNumber));
        Assert.Equal(expected, pattern);
        Assert.Equal(expectedStartNumber, startNumber);
    }

    [Fact]
    public void TryCreatePattern_RejectsFileNamesWithoutFrameNumbers()
    {
        Assert.False(ImageSequenceJobBuilder.TryCreatePattern(@"C:\Frames\cover.png", out var pattern));
        Assert.Equal(string.Empty, pattern);
        Assert.False(ImageSequenceJobBuilder.TryCreatePattern(string.Empty, out _));
    }

    [Fact]
    public void Build_RejectsPatternsWithoutPlaceholderAndInvalidSettings()
    {
        var builder = new ImageSequenceJobBuilder();

        Assert.Throws<ArgumentException>(() => builder.Build(
            @"C:\Frames\cover.png",
            "out.mp4",
            new ImageSequenceSettings()));

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Build(
            "frame_%d.png",
            "out.mp4",
            new ImageSequenceSettings { FrameRate = 0 }));

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Build(
            "frame_%d.png",
            "out.mp4",
            new ImageSequenceSettings { Crf = 64 }));

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Build(
            "frame_%d.png",
            "out.mp4",
            new ImageSequenceSettings { StartNumber = -1 }));
    }
}
