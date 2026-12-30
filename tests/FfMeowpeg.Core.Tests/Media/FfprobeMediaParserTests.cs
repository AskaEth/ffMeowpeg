using System.Text.Json;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Media;

namespace FfMeowpeg.Core.Tests.Media;

public sealed class FfprobeMediaParserTests
{
    [Fact]
    public void Parse_ReadsEightBitMp4FormatAndStreams()
    {
        var info = FfprobeMediaParser.Parse(MediaSamples.EightBitMp4, "/media/sample8.mp4");

        Assert.Equal("/media/sample8.mp4", info.Path);
        Assert.Equal("mov,mp4,m4a,3gp,3g2,mj2", info.FormatName);
        Assert.Equal("QuickTime / MOV", info.FormatLongName);
        Assert.Equal(TimeSpan.FromSeconds(2), info.Duration);
        Assert.Equal(494122, info.SizeBytes!.Value);
        Assert.Equal(1976488, info.BitRate!.Value);
        Assert.Equal("Lavf62.12.101", info.Tags!["encoder"]);

        Assert.NotNull(info.Streams);
        Assert.Equal(
            new[] { MediaStreamKind.Video, MediaStreamKind.Audio },
            info.Streams!.Select(stream => stream.Kind));

        var video = info.Streams[0];
        Assert.Equal(MediaStreamKind.Video, video.Kind);
        Assert.Equal("h264", video.CodecName);
        Assert.Equal("Constrained Baseline", video.Profile);
        Assert.Equal(640, video.Width);
        Assert.Equal(360, video.Height);
        Assert.Equal(30000d / 1001d, video.FrameRate!.Value, 9);
        Assert.Equal(8, video.BitDepth);
        Assert.Equal("yuv420p", video.PixelFormat);
        Assert.Equal(1895832, video.BitRate!.Value);
        Assert.Equal("und", video.Language);
        Assert.Null(video.Rotation);
        Assert.Null(video.Color);

        var audio = info.Streams[1];
        Assert.Equal(MediaStreamKind.Audio, audio.Kind);
        Assert.Equal("aac", audio.CodecName);
        Assert.Equal("fltp", audio.SampleFormat);
        Assert.Equal(48000, audio.SampleRate);
        Assert.Equal(1, audio.Channels);
        Assert.Equal("mono", audio.ChannelLayout);
        Assert.Equal(96890, audio.BitRate!.Value);
        Assert.Null(audio.BitDepth);
        Assert.Equal(TimeSpan.FromSeconds(2), audio.Duration);
    }

    [Fact]
    public void Parse_ReadsTenBitHdrStreamAndDerivesBitDepthFromPixelFormat()
    {
        var info = FfprobeMediaParser.Parse(MediaSamples.TenBitHdrMp4, "/media/sample10bit.mp4");

        var video = Assert.Single(info.Streams!);

        Assert.Equal(MediaStreamKind.Video, video.Kind);
        Assert.Equal("hevc", video.CodecName);
        Assert.Equal("Main 10", video.Profile);
        Assert.Equal(1280, video.Width);
        Assert.Equal(720, video.Height);
        Assert.Equal(24000d / 1001d, video.FrameRate!.Value, 9);
        Assert.Equal("yuv420p10le", video.PixelFormat);
        Assert.Equal(10, video.BitDepth);

        Assert.NotNull(video.Color);
        Assert.Equal("tv", video.Color!.Range);
        Assert.Equal("bt2020nc", video.Color.Space);
        Assert.Equal("smpte2084", video.Color.Transfer);
        Assert.Equal("bt2020", video.Color.Primaries);

        Assert.Equal(TimeSpan.FromSeconds(2.002), info.Duration);
        Assert.Equal(394503, info.SizeBytes!.Value);
    }

    [Fact]
    public void Parse_ReadsRotationFromSideData()
    {
        var info = FfprobeMediaParser.Parse(MediaSamples.RotatedStreams, "/media/rotated.mp4");

        var video = Assert.Single(info.Streams!);
        Assert.Equal(90, video.Rotation);
        Assert.Equal(30000d / 1001d, video.FrameRate!.Value, 9);
    }

    [Fact]
    public void Parse_PrefersLegacyRotateTag()
    {
        const string json = """
            {
                "streams": [
                    {
                        "index": 0,
                        "codec_name": "h264",
                        "codec_type": "video",
                        "width": 1920,
                        "height": 1080,
                        "avg_frame_rate": "25/1",
                        "tags": {
                            "rotate": "-90"
                        }
                    }
                ]
            }
            """;

        var info = FfprobeMediaParser.Parse(json, "clip.mov");
        var video = Assert.Single(info.Streams!);

        Assert.Equal(-90, video.Rotation);
        Assert.Equal(25, video.FrameRate!.Value);
        Assert.Null(info.Duration);
    }

    [Fact]
    public void Parse_HandlesUnavailableValuesAndImageContainers()
    {
        var info = FfprobeMediaParser.Parse(MediaSamples.Unavailable, "/media/frame.jpg");

        Assert.Null(info.Duration);
        Assert.Null(info.BitRate);
        Assert.Equal(1234, info.SizeBytes!.Value);

        var image = Assert.Single(info.Streams!);
        Assert.Equal(MediaStreamKind.Image, image.Kind);
        Assert.Null(image.FrameRate);
        Assert.Null(image.Duration);
        Assert.Null(image.BitRate);
        Assert.Equal(8, image.BitDepth);
    }

    [Fact]
    public void Parse_TreatsAttachedPictureAsImageStream()
    {
        const string json = """
            {
                "streams": [
                    {
                        "index": 0,
                        "codec_name": "mp3",
                        "codec_type": "audio",
                        "sample_fmt": "s16p",
                        "sample_rate": "44100",
                        "channels": 2
                    },
                    {
                        "index": 1,
                        "codec_name": "mjpeg",
                        "codec_type": "video",
                        "width": 600,
                        "height": 600,
                        "disposition": {
                            "attached_pic": 1
                        }
                    }
                ],
                "format": {
                    "format_name": "mp3",
                    "duration": "180.5"
                }
            }
            """;

        var info = FfprobeMediaParser.Parse(json, "song.mp3");
        var streams = info.Streams!;

        Assert.Equal(
            new[] { MediaStreamKind.Audio, MediaStreamKind.Image },
            streams.Select(stream => stream.Kind));
        Assert.Equal(MediaStreamKind.Audio, streams[0].Kind);
        Assert.Equal(16, streams[0].BitDepth);
        Assert.Equal(MediaStreamKind.Image, streams[1].Kind);
        Assert.Equal(TimeSpan.FromSeconds(180.5), info.Duration);
    }

    [Fact]
    public void Parse_FallsBackToLongestStreamDuration()
    {
        const string json = """
            {
                "streams": [
                    {
                        "index": 0,
                        "codec_name": "h264",
                        "codec_type": "video",
                        "duration": "12.5"
                    }
                ],
                "format": {
                    "format_name": "matroska,webm"
                }
            }
            """;

        var info = FfprobeMediaParser.Parse(json, "clip.mkv");

        Assert.Equal(TimeSpan.FromSeconds(12.5), info.Duration);
        Assert.Null(info.BitRate);
    }

    [Fact]
    public void Parse_ThrowsJsonExceptionForMalformedOutput()
    {
        Assert.ThrowsAny<JsonException>(() => FfprobeMediaParser.Parse("{ \"streams\": [", "clip.mp4"));
        Assert.Throws<ArgumentException>(() => FfprobeMediaParser.Parse(string.Empty, "clip.mp4"));
        Assert.Throws<ArgumentException>(() => FfprobeMediaParser.Parse("{}", " "));
    }
}
