using System.Globalization;
using FfMeowpeg.Core.Media;
using FfMeowpeg.Core.Tests.Media;
using FfMeowpeg.Core.Video;

namespace FfMeowpeg.Core.Tests.Video;

public sealed class HevcCompressionTests
{
    [Theory]
    [InlineData(VideoEncoder.LibX265, "-crf", 21, 24, 27)]
    [InlineData(VideoEncoder.NvencHevc, "-cq", 20, 23, 26)]
    [InlineData(VideoEncoder.QsvHevc, "-global_quality", 20, 23, 26)]
    [InlineData(VideoEncoder.AmfHevc, "-qp_i", 19, 22, 25)]
    public void Levels_UseNativeQualityOptionsInPreviewAndQueue(
        VideoEncoder encoder, string option, int quality, int balanced, int smallSize)
    {
        var source = FfprobeMediaParser.Parse(MediaSamples.EightBitMp4, "in.mp4");
        Verify(HevcCompressionLevel.Quality, quality);
        Verify(HevcCompressionLevel.Balanced, balanced);
        Verify(HevcCompressionLevel.SmallSize, smallSize);

        void Verify(HevcCompressionLevel level, int expected)
        {
            var settings = new VideoSettings
            {
                Encoder = encoder,
                Quality = HevcCompression.GetQuality(encoder, level),
                Audio = VideoAudioMode.Aac128,
            };
            var preview = VideoJobBuilder.Build("in.mp4", "out.mp4", settings, source).ToList();
            var job = VideoJobBuilder.BuildDefinition("in.mp4", "out.mp4", settings, source);
            Assert.Equal(preview, job.Arguments);
            Assert.Contains(option, preview);
            var target = expected.ToString(CultureInfo.InvariantCulture);
            Assert.Equal(target, preview[preview.IndexOf(option) + 1]);
            if (encoder == VideoEncoder.AmfHevc)
            {
                Assert.Contains("-qp_p", preview);
                Assert.Equal(target, preview[preview.IndexOf("-qp_p") + 1]);
            }
        }
    }

    [Theory]
    [InlineData(VideoEncoder.Auto)]
    [InlineData(VideoEncoder.LibX264)]
    public void Levels_RequireResolvedHevcEncoder(VideoEncoder encoder) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            HevcCompression.GetQuality(encoder, HevcCompressionLevel.Balanced));
}
