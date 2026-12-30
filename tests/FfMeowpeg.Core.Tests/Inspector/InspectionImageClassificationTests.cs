using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Inspector;

namespace FfMeowpeg.Core.Tests.Inspector;

/// <summary>
/// Covers the still-image rules: a one-frame image stream is an image, an animated GIF/APNG stays a video,
/// and an image extension alone cannot turn a real video into an image.
/// </summary>
public sealed class InspectionImageClassificationTests
{
    [Fact]
    public void Parse_ClassifiesJpegStillAsImageAndSplitsTheCounts()
    {
        var result = InspectionParser.Parse(InspectionSamples.ImageJpeg, "still.jpg");

        Assert.Equal(0, result.VideoStreamCount);
        Assert.Equal(1, result.ImageStreamCount);
        Assert.True(result.IsStillImageFile);

        var image = Assert.Single(result.Streams);
        Assert.Equal(MediaStreamKind.Image, image.Kind);
        Assert.Equal("mjpeg", image.CodecName);
        // The raw probe values stay available even though the page hides them.
        Assert.Equal(25d, image.FrameRate!.Value, 3);
        Assert.Equal(TimeSpan.FromSeconds(0.04), image.Duration);
        Assert.Equal(1745600, result.Format.BitRate!.Value);
        Assert.Equal(TimeSpan.FromSeconds(0.04), result.Format.Duration);
    }

    [Fact]
    public void Parse_ClassifiesPngPipeStillAsImage()
    {
        var result = InspectionParser.Parse(InspectionSamples.ImagePng, "still.png");

        Assert.Equal(MediaStreamKind.Image, Assert.Single(result.Streams).Kind);
        Assert.Equal(0, result.VideoStreamCount);
        Assert.Equal(1, result.ImageStreamCount);
        Assert.True(result.IsStillImageFile);
    }

    [Fact]
    public void Parse_KeepsAnimatedGifAsVideo()
    {
        var result = InspectionParser.Parse(InspectionSamples.AnimatedGif, "anim.gif");

        Assert.Equal(1, result.VideoStreamCount);
        Assert.Equal(0, result.ImageStreamCount);
        Assert.False(result.IsStillImageFile);

        var video = Assert.Single(result.Streams);
        Assert.Equal(MediaStreamKind.Video, video.Kind);
        Assert.Equal(10, video.FrameRate!.Value, 3);
        Assert.Equal(TimeSpan.FromSeconds(1), video.Duration);
    }

    [Fact]
    public void Parse_KeepsRealAnimatedApngAsVideoThoughTheExtensionIsPng()
    {
        // Real shape: format/codec "apng", avg_frame_rate 10/1, no nb_frames and no duration.
        var result = InspectionParser.Parse(InspectionSamples.AnimatedApng, "anim.png");

        Assert.Equal(MediaStreamKind.Video, Assert.Single(result.Streams).Kind);
        Assert.Equal(1, result.VideoStreamCount);
        Assert.Equal(0, result.ImageStreamCount);
        Assert.False(result.IsStillImageFile);
    }

    [Fact]
    public void Parse_KeepsRealAnimatedWebpAsVideo()
    {
        var result = InspectionParser.Parse(InspectionSamples.AnimatedWebp, "anim.webp");

        Assert.Equal(MediaStreamKind.Video, Assert.Single(result.Streams).Kind);
        Assert.Equal(1, result.VideoStreamCount);
        Assert.Equal(0, result.ImageStreamCount);
    }

    [Fact]
    public void Parse_ClassifiesSingleFramePngWrittenAsApngAsImage()
    {
        // ffmpeg writes a one-frame APNG as a plain PNG (png_pipe / codec png, avg_frame_rate 25/1).
        var result = InspectionParser.Parse(InspectionSamples.SingleFramePng, "single_apng.png");

        Assert.Equal(MediaStreamKind.Image, Assert.Single(result.Streams).Kind);
        Assert.Equal(1, result.ImageStreamCount);
        Assert.Equal(0, result.VideoStreamCount);
        Assert.True(result.IsStillImageFile);
    }

    [Fact]
    public void Parse_TreatsSingleFrameGifAsStillImage()
    {
        var stillGif = InspectionSamples.AnimatedGif
            .Replace("\"nb_frames\": \"10\"", "\"nb_frames\": \"1\"", StringComparison.Ordinal)
            .Replace("\"duration\": \"1.000000\"", "\"duration\": \"0.100000\"", StringComparison.Ordinal);

        var result = InspectionParser.Parse(stillGif, "still.gif");

        Assert.Equal(MediaStreamKind.Image, Assert.Single(result.Streams).Kind);
        Assert.Equal(1, result.ImageStreamCount);
        Assert.True(result.IsStillImageFile);
    }

    [Fact]
    public void Parse_KeepsVideoWithAnImageExtensionAsVideo()
    {
        var result = InspectionParser.Parse(InspectionSamples.TenBitHdrVideo, "renamed.png");

        Assert.Equal(MediaStreamKind.Video, Assert.Single(result.Streams).Kind);
        Assert.Equal(1, result.VideoStreamCount);
        Assert.Equal(0, result.ImageStreamCount);
        Assert.False(result.IsStillImageFile);
    }

    [Fact]
    public void Parse_KeepsCoverArtAsImageRegardlessOfTheContainer()
    {
        var withCoverArt = InspectionSamples.TenBitHdrVideo.Replace(
            "\"attached_pic\": 0",
            "\"attached_pic\": 1",
            StringComparison.Ordinal);

        var result = InspectionParser.Parse(withCoverArt, "audio.m4a");

        Assert.Equal(MediaStreamKind.Image, Assert.Single(result.Streams).Kind);
        Assert.Equal(1, result.ImageStreamCount);
        Assert.Equal(0, result.VideoStreamCount);
    }
}
