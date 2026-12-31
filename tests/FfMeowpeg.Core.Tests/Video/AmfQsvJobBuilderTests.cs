using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Video;

namespace FfMeowpeg.Core.Tests.Video;

public sealed class AmfQsvJobBuilderTests
{
    private const string Input = @"D:\Media\C0001.MP4";
    private const string Output = @"D:\Out\C0001_ffmeowpeg.mp4";

    [Fact]
    public void AmfHevcEightBit_UsesCqpWithNv12AndTranscodingUsage()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.AmfHevc,
            Speed = VideoSpeed.Balanced,
            Quality = 24,
            Container = VideoContainer.Mp4,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Copy,
        };

        var arguments = VideoJobBuilder.Build(Input, Output, settings, Source());

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", Input,
                "-map", "0:V:0", "-map", "0:a:0?",
                "-c:v", "hevc_amf", "-usage", "transcoding", "-quality", "balanced",
                "-rc", "cqp", "-qp_i", "24", "-qp_p", "24",
                "-pix_fmt", "nv12",
                "-c:a", "copy",
                "-movflags", "+faststart", "-tag:v", "hvc1",
                Output,
            },
            arguments);
    }

    [Fact]
    public void AmfHevcTenBit_UsesP010Main10QualityPresetAndHdrSignalling()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.AmfHevc,
            Speed = VideoSpeed.Quality,
            Quality = 22,
            Container = VideoContainer.Mp4,
            BitDepth = VideoBitDepthMode.Ten,
            Hdr = VideoHdrMode.Preserve,
            Audio = VideoAudioMode.Aac320,
        };

        var arguments = VideoJobBuilder.Build(Input, Output, settings, Source(tenBit: true, hdr: true));

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", Input,
                "-map", "0:V:0", "-map", "0:a:0?",
                "-c:v", "hevc_amf", "-usage", "transcoding", "-quality", "quality",
                "-rc", "cqp", "-qp_i", "22", "-qp_p", "22",
                "-pix_fmt", "p010le", "-profile:v", "main10",
                "-colorspace", "bt2020nc", "-color_primaries", "bt2020", "-color_trc", "smpte2084",
                "-c:a", "aac", "-b:a", "320k",
                "-movflags", "+faststart", "-tag:v", "hvc1",
                Output,
            },
            arguments);
    }

    [Fact]
    public void AmfH264EightBit_UsesSpeedPresetAndDropsAudio()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.AmfH264,
            Speed = VideoSpeed.Fast,
            Quality = 20,
            Container = VideoContainer.Mkv,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Remove,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mp4", @"D:\out.mkv", settings, Source());

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"D:\in.mp4",
                "-map", "0:V:0",
                "-c:v", "h264_amf", "-usage", "transcoding", "-quality", "speed",
                "-rc", "cqp", "-qp_i", "20", "-qp_p", "20",
                "-pix_fmt", "nv12",
                "-an",
                @"D:\out.mkv",
            },
            arguments);
    }

    [Fact]
    public void AmfAv1InWebm_UsesNv12WithoutFastStart()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.AmfAv1,
            Speed = VideoSpeed.Quality,
            Quality = 40,
            Container = VideoContainer.Webm,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Remove,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.webm", settings, Source());

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"D:\in.mkv",
                "-map", "0:V:0",
                "-c:v", "av1_amf", "-usage", "transcoding", "-quality", "quality",
                "-rc", "cqp", "-qp_i", "40", "-qp_p", "40",
                "-pix_fmt", "nv12",
                "-an",
                @"D:\out.webm",
            },
            arguments);
    }

    [Fact]
    public void QsvHevcEightBit_UsesPresetAndGlobalQuality()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.QsvHevc,
            Speed = VideoSpeed.Fast,
            Quality = 23,
            Container = VideoContainer.Mp4,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Copy,
        };

        var arguments = VideoJobBuilder.Build(Input, Output, settings, Source());

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", Input,
                "-map", "0:V:0", "-map", "0:a:0?",
                "-c:v", "hevc_qsv", "-preset", "veryfast", "-global_quality", "23",
                "-pix_fmt", "nv12",
                "-c:a", "copy",
                "-movflags", "+faststart", "-tag:v", "hvc1",
                Output,
            },
            arguments);
    }

    [Fact]
    public void QsvHevcTenBit_UsesP010AndMain10()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.QsvHevc,
            Speed = VideoSpeed.Quality,
            Quality = 23,
            Container = VideoContainer.Mkv,
            BitDepth = VideoBitDepthMode.Ten,
            Audio = VideoAudioMode.Copy,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.mkv", settings, Source(tenBit: true));

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"D:\in.mkv",
                "-map", "0:V:0", "-map", "0:a:0?",
                "-c:v", "hevc_qsv", "-preset", "slow", "-global_quality", "23",
                "-pix_fmt", "p010le", "-profile:v", "main10",
                "-c:a", "copy",
                @"D:\out.mkv",
            },
            arguments);
    }

    [Fact]
    public void QsvAv1TenBitInWebm_KeepsP010WithoutAProfileFlag()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.QsvAv1,
            Speed = VideoSpeed.Balanced,
            Quality = 32,
            Container = VideoContainer.Webm,
            BitDepth = VideoBitDepthMode.Ten,
            Audio = VideoAudioMode.Opus192,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.webm", settings, Source(tenBit: true));

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"D:\in.mkv",
                "-map", "0:V:0", "-map", "0:a:0?",
                "-c:v", "av1_qsv", "-preset", "medium", "-global_quality", "32",
                "-pix_fmt", "p010le",
                "-c:a", "libopus", "-b:a", "192k",
                @"D:\out.webm",
            },
            arguments);
    }

    [Fact]
    public void AmfH264WithExplicitTenBit_IsRejected()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.AmfH264,
            BitDepth = VideoBitDepthMode.Ten,
        };

        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(Input, Output, settings, Source()));

        Assert.Contains("10bit", exception.Message);
    }

    [Theory]
    [InlineData(VideoEncoder.AmfHevc, 52)]
    [InlineData(VideoEncoder.QsvHevc, 52)]
    public void HevcHardwareQualityAbove51_IsRejected(VideoEncoder encoder, int quality)
    {
        var settings = new VideoSettings { Encoder = encoder, Quality = quality };

        Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(Input, Output, settings, Source()));
    }

    [Fact]
    public void AmfAv1AcceptsQualityUpTo63()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.AmfAv1,
            Quality = 60,
            Container = VideoContainer.Mkv,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Copy,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.mkv", settings, Source());

        Assert.Contains("60", arguments);
        Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.mkv", settings with { Quality = 64 }, Source()));
    }

    [Theory]
    [InlineData(VideoContainer.Webm, VideoEncoder.AmfHevc)]
    [InlineData(VideoContainer.Mov, VideoEncoder.AmfAv1)]
    [InlineData(VideoContainer.Ts, VideoEncoder.QsvAv1)]
    public void ContainerRejectsCodecItCannotCarry(VideoContainer container, VideoEncoder encoder)
    {
        var settings = new VideoSettings
        {
            Encoder = encoder,
            Container = container,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Remove,
        };

        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.out", settings, Source()));

        Assert.Contains("不支持", exception.Message);
    }

    [Theory]
    [InlineData(VideoContainer.Mp4, VideoEncoder.AmfAv1)]
    [InlineData(VideoContainer.Mov, VideoEncoder.QsvHevc)]
    [InlineData(VideoContainer.Webm, VideoEncoder.AmfAv1)]
    [InlineData(VideoContainer.Webm, VideoEncoder.QsvAv1)]
    [InlineData(VideoContainer.Ts, VideoEncoder.AmfH264)]
    public void ContainerAcceptsHardwareCodec(VideoContainer container, VideoEncoder encoder)
    {
        var settings = new VideoSettings
        {
            Encoder = encoder,
            Container = container,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = container == VideoContainer.Webm ? VideoAudioMode.Opus192 : VideoAudioMode.Copy,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.out", settings, Source());

        Assert.Contains(VideoEncoders.Get(encoder).FfmpegName, arguments);
    }

    [Theory]
    [InlineData(VideoEncoder.AmfHevc, false)]
    [InlineData(VideoEncoder.AmfHevc, true)]
    [InlineData(VideoEncoder.AmfH264, false)]
    [InlineData(VideoEncoder.AmfAv1, false)]
    [InlineData(VideoEncoder.QsvHevc, false)]
    [InlineData(VideoEncoder.QsvHevc, true)]
    [InlineData(VideoEncoder.QsvAv1, true)]
    public void ProbeArguments_EncodeOneFrameToNullWithTheProductionOptions(VideoEncoder encoder, bool tenBit)
    {
        var arguments = VideoJobBuilder.BuildProbeArguments(encoder, tenBit);

        var name = VideoEncoders.Get(encoder).FfmpegName;
        var pixelFormat = tenBit
            ? encoder == VideoEncoder.QsvAv1
                ? new[] { "-pix_fmt", "p010le" }
                : new[] { "-pix_fmt", "p010le", "-profile:v", "main10" }
            : new[] { "-pix_fmt", "nv12" };

        var expected = new[]
        {
            "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
            "-f", "lavfi", "-i", "color=c=black:s=320x240:d=0.04",
            "-frames:v", "1",
            "-c:v", name,
        }
            .Concat(EncoderOptions(encoder))
            .Concat(pixelFormat)
            .Concat(["-f", "null", "-"]);

        Assert.Equal(expected, arguments);
    }

    [Fact]
    public void ProbeArguments_ForCpuEncoder_AreRejected()
    {
        Assert.Throws<ArgumentException>(() => VideoJobBuilder.BuildProbeArguments(VideoEncoder.LibX265, false));
    }

    [Fact]
    public void ProbeArguments_ForTenBitUnsupportedEncoder_AreRejected()
    {
        Assert.Throws<ArgumentException>(() => VideoJobBuilder.BuildProbeArguments(VideoEncoder.AmfH264, true));
    }

    private static string[] EncoderOptions(VideoEncoder encoder) => encoder switch
    {
        VideoEncoder.AmfHevc or VideoEncoder.AmfH264 or VideoEncoder.AmfAv1 =>
            ["-usage", "transcoding", "-quality", "balanced", "-rc", "cqp", "-qp_i", "24", "-qp_p", "24"],
        _ => ["-preset", "medium", "-global_quality", "24"],
    };

    private static MediaInfo Source(
        bool tenBit = false,
        bool hdr = false,
        string? audioCodec = "aac")
    {
        var streams = new List<MediaStreamInfo>
        {
            new(
                0,
                MediaStreamKind.Video,
                "hevc",
                Width: 3840,
                Height: 2160,
                BitDepth: tenBit ? 10 : 8,
                PixelFormat: tenBit ? "yuv420p10le" : "yuv420p",
                Color: hdr ? new ColorInfo("tv", "bt2020nc", "smpte2084", "bt2020") : new ColorInfo("tv", "bt709", "bt709", "bt709")),
        };

        if (audioCodec is not null)
        {
            streams.Add(new MediaStreamInfo(1, MediaStreamKind.Audio, audioCodec));
        }

        return new MediaInfo(
            "source.mp4",
            "mov,mp4,m4a,3gp,3g2,mj2",
            Duration: TimeSpan.FromSeconds(10),
            Streams: streams);
    }
}
