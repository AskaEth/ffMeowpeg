using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Image;

namespace FfMeowpeg.Core.Tests.Image;

public sealed class ImageInputClassifierTests
{
    [Theory]
    [InlineData("png_pipe")]
    [InlineData("jpeg_pipe")]
    [InlineData("webp_pipe")]
    [InlineData("jpegxl_pipe")]
    public void ImagePipes_AreStill(string format)
    {
        var info = Info(format, null, Stream(0, MediaStreamKind.Image, "png"));

        Assert.True(ImageInputClassifier.IsStillImage(info));
    }

    [Fact]
    public void AvifStill_IsStillDespiteTheMovContainer()
    {
        var info = Info(
            "mov,mp4,m4a,3gp,3g2,mj2",
            null,
            Stream(0, MediaStreamKind.Video, "av1"));

        Assert.True(ImageInputClassifier.IsStillImage(info));
    }

    [Fact]
    public void StillGif_IsStillButAnAnimatedGifIsNot()
    {
        var still = Info("gif", null, Stream(0, MediaStreamKind.Video, "gif"));
        Assert.True(ImageInputClassifier.IsStillImage(still));

        var animated = Info("gif", TimeSpan.FromSeconds(2), Stream(0, MediaStreamKind.Video, "gif"));
        Assert.False(ImageInputClassifier.IsStillImage(animated));
    }

    [Fact]
    public void VideoWithAnAttachedCover_IsNotStill()
    {
        var info = Info(
            "mov,mp4,m4a,3gp,3g2,mj2",
            TimeSpan.FromSeconds(1),
            Stream(0, MediaStreamKind.Video, "h264"),
            Stream(1, MediaStreamKind.Image, "mjpeg"));

        Assert.False(ImageInputClassifier.IsStillImage(info));
    }

    [Fact]
    public void PlainVideo_IsNotStill()
    {
        var info = Info(
            "mov,mp4,m4a,3gp,3g2,mj2",
            TimeSpan.FromSeconds(1),
            Stream(0, MediaStreamKind.Video, "h264"));

        Assert.False(ImageInputClassifier.IsStillImage(info));
    }

    private static MediaInfo Info(string format, TimeSpan? duration, params MediaStreamInfo[] streams) =>
        new("input", format, Duration: duration, Streams: streams);

    private static MediaStreamInfo Stream(int index, MediaStreamKind kind, string codec) =>
        new(index, kind, codec);
}
