using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Inspector;
using FfMeowpeg.Core.Tests.Media;

namespace FfMeowpeg.Core.Tests.Inspector;

/// <summary>
/// Locks the overview text and the still-image display policy that the inspector row/detail view use, so
/// a JPEG never shows a synthetic 25 fps or a container bit rate again.
/// </summary>
public sealed class InspectionDisplayTests
{
    [Fact]
    public void DescribeStreamCounts_ListsImagesSeparatelyFromVideo()
    {
        var jpeg = InspectionParser.Parse(InspectionSamples.ImageJpeg, "still.jpg");
        var png = InspectionParser.Parse(InspectionSamples.ImagePng, "still.png");
        var gif = InspectionParser.Parse(InspectionSamples.AnimatedGif, "anim.gif");
        var video = InspectionParser.Parse(MediaSamples.EightBitMp4, "clip.mp4");

        Assert.Equal("视频 0、图像 1、音频 0、字幕 0", InspectionDisplay.DescribeStreamCounts(jpeg));
        Assert.Equal("视频 0、图像 1、音频 0、字幕 0", InspectionDisplay.DescribeStreamCounts(png));
        Assert.Equal("视频 1、图像 0、音频 0、字幕 0", InspectionDisplay.DescribeStreamCounts(gif));
        Assert.Equal("视频 1、图像 0、音频 1、字幕 0", InspectionDisplay.DescribeStreamCounts(video));
    }

    [Fact]
    public void EncoderForDisplay_SeparatesTrackEncoderFromCodecAndMuxer()
    {
        var file = InspectionParser.Parse(InspectionSamples.TenBitHdrVideo, "sample.mp4");
        var stream = Assert.Single(file.Streams);

        Assert.Equal("hevc", stream.CodecName);
        Assert.Equal("Lavc62.28.101 libx265", InspectionDisplay.EncoderForDisplay(stream));
        Assert.Equal("Lavf62.12.101", CaptureMetadataReader.FromTags(file).ContainerEncoder);
    }

    [Fact]
    public void EncoderForDisplay_UsesOnlyTagsOnEachTrack()
    {
        var file = InspectionParser.Parse(
            """
            {
              "streams": [
                { "index": 0, "codec_type": "video", "codec_name": "hevc",
                  "tags": { "ENCODER": " Lavc63.24.100 hevc_nvenc ", "writing_library": "other" } },
                { "index": 1, "codec_type": "video", "codec_name": "hevc", "tags": { "handler_name": "VideoHandler" } },
                { "index": 2, "codec_type": "audio", "codec_name": "opus",
                  "tags": { "encoder": "N/A", "WRITING_LIBRARY": "libopus 1.5.2" } },
                { "index": 3, "codec_type": "video", "codec_name": "mjpeg", "disposition": { "attached_pic": 1 },
                  "tags": { "encoder": "unknown", "Encoded Library": "libjpeg-turbo" } },
                { "index": 4, "codec_type": "audio", "codec_name": "flac", "tags": { "encoder": "Lavf62.12.101" } },
                { "index": 5, "codec_type": "subtitle", "codec_name": "subrip" },
                { "index": 6, "codec_type": "subtitle", "codec_name": "ass", "tags": { "encoder": "Lavc62 ass" } }
              ],
              "format": { "format_name": "matroska,webm", "tags": { "encoder": "Lavf62.12.101", "vendor": "example" } }
            }
            """,
            "tracks.mkv");

        Assert.Equal(MediaStreamKind.Image, file.Streams[3].Kind);
        Assert.Equal(
            new string?[] { "Lavc63.24.100 hevc_nvenc", "未记录", "libopus 1.5.2", "libjpeg-turbo", "未记录", null, "Lavc62 ass" },
            file.Streams.Select(InspectionDisplay.EncoderForDisplay));
        Assert.Equal("未记录", InspectionDisplay.EncoderForDisplay(
            Assert.Single(InspectionParser.Parse(InspectionSamples.ImagePng, "still.png").Streams)));
    }

    [Fact]
    public void StillImages_HideContainerDurationAndBitRate()
    {
        var jpeg = InspectionParser.Parse(InspectionSamples.ImageJpeg, "still.jpg");
        var png = InspectionParser.Parse(InspectionSamples.ImagePng, "still.png");

        Assert.Null(InspectionDisplay.DurationForDisplay(jpeg));
        Assert.Null(InspectionDisplay.BitRateForDisplay(jpeg));
        Assert.Null(InspectionDisplay.DurationForDisplay(png));
        Assert.Null(InspectionDisplay.BitRateForDisplay(png));
    }

    [Fact]
    public void AnimatedGif_KeepsDurationBitRateAndFrameRate()
    {
        var gif = InspectionParser.Parse(InspectionSamples.AnimatedGif, "anim.gif");

        Assert.Equal(TimeSpan.FromSeconds(1), InspectionDisplay.DurationForDisplay(gif));
        Assert.Equal(212160, InspectionDisplay.BitRateForDisplay(gif));
        Assert.True(InspectionDisplay.ShowsFrameRate(gif.Streams[0]));
        // ffprobe reports the GIF bit rate on the format only; the stream has no bit_rate of its own.
        Assert.False(InspectionDisplay.ShowsBitRate(gif.Streams[0]));
    }

    [Fact]
    public void StillImageStream_HidesSyntheticFrameRateAndBitRate()
    {
        var jpeg = InspectionParser.Parse(InspectionSamples.ImageJpeg, "still.jpg");
        var image = Assert.Single(jpeg.Streams);

        Assert.Equal(25d, image.FrameRate!.Value, 3);
        Assert.False(InspectionDisplay.ShowsFrameRate(image));
        Assert.False(InspectionDisplay.ShowsBitRate(image));
    }

    [Fact]
    public void RealVideo_KeepsFrameRateAndBitRate()
    {
        var video = InspectionParser.Parse(MediaSamples.EightBitMp4, "clip.mp4");
        var stream = video.Streams.First(item => item.Kind == MediaStreamKind.Video);

        Assert.True(InspectionDisplay.ShowsFrameRate(stream));
        Assert.True(InspectionDisplay.ShowsBitRate(stream));
    }

    [Fact]
    public void AttachedCoverArt_DoesNotMakeAnAudioFileAStillImageFile()
    {
        var withCoverArtAndAudio = """
            {
                "streams": [
                    { "index": 0, "codec_type": "audio", "codec_name": "aac", "sample_rate": "44100", "channels": 2 },
                    { "index": 1, "codec_type": "video", "codec_name": "mjpeg", "width": 300, "height": 300,
                      "disposition": { "attached_pic": 1 } }
                ],
                "format": { "format_name": "mov,mp4,m4a,3gp,3g2,mj2", "duration": "60.000000" }
            }
            """;

        var result = InspectionParser.Parse(withCoverArtAndAudio, "song.m4a");

        Assert.Equal(1, result.ImageStreamCount);
        Assert.Equal(1, result.AudioStreamCount);
        Assert.False(result.IsStillImageFile);
        Assert.Equal(TimeSpan.FromSeconds(60), InspectionDisplay.DurationForDisplay(result));
    }

    [Fact]
    public void ErrorDocumentWithoutStreams_IsReportedAsUnreadable()
    {
        var result = InspectionParser.Parse(
            """{ "error": { "code": -1094995529, "string": "Invalid data found when processing input" } }""",
            "trunc.mp4");

        Assert.True(InspectionDisplay.HasNothingToInspect(result));
        Assert.Contains("Invalid data found", InspectionDisplay.DescribeDiagnostics(result));
    }

    [Fact]
    public void CleanDocumentWithoutStreams_IsNotTreatedAsUnreadable()
    {
        var result = InspectionParser.Parse("{}", "mystery.bin");

        Assert.False(InspectionDisplay.HasNothingToInspect(result));
        Assert.Equal(string.Empty, InspectionDisplay.DescribeDiagnostics(result));
    }
}
