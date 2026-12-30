using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Video;

namespace FfMeowpeg.Core.Tests.Video;

public sealed class VideoJobBuilderTests
{
    private const string Input = @"D:\Media\索尼 A7S3\C0001.MP4";
    private const string Output = @"D:\Out\C0001_ffmeowpeg.mp4";

    [Fact]
    public void SonyPreset_BuildsCompleteTenBitHevcArgv()
    {
        var settings = VideoBrandPresets.Sony.Settings;
        var source = Source(tenBit: true, hdr: true);

        var arguments = VideoJobBuilder.Build(Input, Output, settings, source);

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", Input,
                "-map", "0:v:0", "-map", "0:a:0?",
                "-c:v", "libx265", "-preset", "slow", "-crf", "23",
                "-pix_fmt", "yuv420p10le", "-profile:v", "main10",
                "-x265-params", "colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc:log-level=error",
                "-vf", "hqdn3d=2:1.5:3:2.25",
                "-c:a", "aac", "-b:a", "192k",
                "-movflags", "+faststart", "-tag:v", "hvc1",
                Output,
            },
            arguments);
    }

    [Fact]
    public void SonyPreset_IgnoresTmcdAndDataStreams()
    {
        var settings = VideoBrandPresets.Sony.Settings;
        var source = Source(tenBit: true, hdr: true);
        var withDataStreams = source with
        {
            Streams = source.Streams!
                .Append(new MediaStreamInfo(2, MediaStreamKind.Data, "unknown"))
                .Append(new MediaStreamInfo(3, MediaStreamKind.Data, "tmcd"))
                .ToArray(),
        };

        var plain = VideoJobBuilder.Build(Input, Output, settings, source);
        var withData = VideoJobBuilder.Build(Input, Output, settings, withDataStreams);

        var mapTargets = withData
            .Select((value, index) => (value, index))
            .Where(item => item.value == "-map")
            .Select(item => withData[item.index + 1])
            .ToArray();
        Assert.Equal(new[] { "0:v:0", "0:a:0?" }, mapTargets);
        Assert.Equal(plain, withData);
    }

    [Fact]
    public void NvencHevc_UsesVbrConstantQualityRecipeAndP010()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.NvencHevc,
            Speed = VideoSpeed.Balanced,
            Quality = 24,
            Container = VideoContainer.Mp4,
            BitDepth = VideoBitDepthMode.Ten,
            Hdr = VideoHdrMode.Preserve,
            Audio = VideoAudioMode.Aac320,
            Brand = VideoBrand.Sony,
        };

        var arguments = VideoJobBuilder.Build(Input, Output, settings);

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", Input,
                "-map", "0:v:0", "-map", "0:a:0?",
                "-c:v", "hevc_nvenc", "-preset", "p6",
                "-rc", "vbr", "-b:v", "0", "-cq", "24", "-multipass", "fullres",
                "-tune", "hq", "-spatial-aq", "1",
                "-pix_fmt", "p010le", "-profile:v", "main10",
                "-colorspace", "bt2020nc", "-color_primaries", "bt2020", "-color_trc", "smpte2084",
                "-c:a", "aac", "-b:a", "320k",
                "-movflags", "+faststart", "-tag:v", "hvc1",
                Output,
            },
            arguments);
    }

    [Fact]
    public void TenBitCpuEncoder_UsesPlanarYuv420P10LeNotP010()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            BitDepth = VideoBitDepthMode.Ten,
            Audio = VideoAudioMode.Copy,
            Hdr = VideoHdrMode.Auto,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.mp4", settings, Source(tenBit: true));

        Assert.Contains("yuv420p10le", arguments);
        Assert.DoesNotContain("p010le", arguments);
    }

    [Fact]
    public void FilterChain_OrdersTonemapDeinterlaceDenoiseCropScaleRotateFpsSharpen()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            Speed = VideoSpeed.Fast,
            Quality = 26,
            Container = VideoContainer.Mkv,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.TonemapToSdr,
            Deinterlace = true,
            Denoise = VideoDenoise.Medium,
            Sharpen = VideoSharpen.Light,
            Crop = new VideoCrop(1920, 1080),
            Width = 1280,
            Height = 720,
            FrameRate = 29.97,
            Rotation = VideoRotation.Clockwise90,
            Audio = VideoAudioMode.Copy,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.mkv", settings, Source(tenBit: true, hdr: true));

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"D:\in.mkv",
                "-map", "0:v:0", "-map", "0:a:0?",
                "-c:v", "libx265", "-preset", "faster", "-crf", "26",
                "-pix_fmt", "yuv420p",
                "-x265-params", "log-level=error",
                "-vf",
                "zscale=tin=smpte2084:pin=bt2020:min=bt2020nc:rin=tv:t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,"
                + "tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p,"
                + "bwdif=mode=send_frame:parity=auto:deint=all,"
                + "hqdn3d=4:3:6:4.5,crop=1920:1080:0:0,scale=1280:720:flags=lanczos,"
                + "transpose=1,fps=29.97,unsharp=5:5:0.8:5:5:0",
                "-c:a", "copy",
                @"D:\out.mkv",
            },
            arguments);
    }

    [Fact]
    public void ScaleWithSingleDimensionKeepsAspectThroughMinusTwo()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX264,
            Width = 1920,
            Container = VideoContainer.Mkv,
            Audio = VideoAudioMode.Copy,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.mkv", settings, Source());

        Assert.Contains("scale=1920:-2:flags=lanczos", arguments);
    }

    [Fact]
    public void LibX264_BuildsEightBitCrfArgvWithCopiedAudio()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX264,
            Speed = VideoSpeed.Balanced,
            Quality = 20,
            Container = VideoContainer.Mkv,
            BitDepth = VideoBitDepthMode.Auto,
            Hdr = VideoHdrMode.Auto,
            Audio = VideoAudioMode.Copy,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mov", @"D:\out.mkv", settings, Source());

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"D:\in.mov",
                "-map", "0:v:0", "-map", "0:a:0?",
                "-c:v", "libx264", "-preset", "medium", "-crf", "20",
                "-pix_fmt", "yuv420p",
                "-c:a", "copy",
                @"D:\out.mkv",
            },
            arguments);
    }

    [Fact]
    public void AudioRemove_DropsAudioMapAndAddsAn()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            Container = VideoContainer.Mp4,
            Audio = VideoAudioMode.Remove,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mp4", @"D:\out.mp4", settings, Source());

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"D:\in.mp4",
                "-map", "0:v:0",
                "-c:v", "libx265", "-preset", "medium", "-crf", "24",
                "-pix_fmt", "yuv420p",
                "-x265-params", "log-level=error",
                "-an",
                "-movflags", "+faststart", "-tag:v", "hvc1",
                @"D:\out.mp4",
            },
            arguments);
    }

    [Fact]
    public void SvtAv1Webm_BuildsTenBitArgvWithoutFastStart()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.SvtAv1,
            Speed = VideoSpeed.Balanced,
            Quality = 32,
            Container = VideoContainer.Webm,
            BitDepth = VideoBitDepthMode.Ten,
            Hdr = VideoHdrMode.Auto,
            Audio = VideoAudioMode.Remove,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.webm", settings, Source(tenBit: true));

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"D:\in.mkv",
                "-map", "0:v:0",
                "-c:v", "libsvtav1", "-preset", "8", "-crf", "32",
                "-pix_fmt", "yuv420p10le",
                "-an",
                @"D:\out.webm",
            },
            arguments);
    }

    [Fact]
    public void ProRes_BuildsMovArgvWithProfileAndVendor()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.ProRes,
            Container = VideoContainer.Mov,
            Audio = VideoAudioMode.Copy,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mov", @"D:\out.mov", settings, Source(tenBit: true));

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"D:\in.mov",
                "-map", "0:v:0", "-map", "0:a:0?",
                "-c:v", "prores_ks", "-profile:v", "3", "-vendor", "apl0",
                "-pix_fmt", "yuv422p10le",
                "-c:a", "copy",
                "-movflags", "+faststart",
                @"D:\out.mov",
            },
            arguments);
    }

    [Fact]
    public void DnxHr_UsesHqxProfileAndTenBitPixelFormat()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.DnxHr,
            Container = VideoContainer.Mkv,
            BitDepth = VideoBitDepthMode.Ten,
            Audio = VideoAudioMode.Copy,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mov", @"D:\out.mkv", settings, Source(tenBit: true));

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"D:\in.mov",
                "-map", "0:v:0", "-map", "0:a:0?",
                "-c:v", "dnxhd", "-profile:v", "dnxhr_hqx",
                "-pix_fmt", "yuv422p10le",
                "-c:a", "copy",
                @"D:\out.mkv",
            },
            arguments);
    }

    [Fact]
    public void Vp9Webm_UsesProfileTwoForTenBitAndOpusAudio()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.Vp9,
            Speed = VideoSpeed.Balanced,
            Quality = 31,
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
                "-map", "0:v:0", "-map", "0:a:0?",
                "-c:v", "libvpx-vp9", "-crf", "31", "-b:v", "0", "-row-mt", "1", "-cpu-used", "2",
                "-pix_fmt", "yuv420p10le", "-profile:v", "2",
                "-c:a", "libopus", "-b:a", "192k",
                @"D:\out.webm",
            },
            arguments);
    }

    [Fact]
    public void Ffv1_KeepsLevelThreeAndTakesNoQualityValue()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.Ffv1,
            Container = VideoContainer.Mkv,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Copy,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.mkv", settings, Source());

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"D:\in.mkv",
                "-map", "0:v:0", "-map", "0:a:0?",
                "-c:v", "ffv1", "-level", "3",
                "-pix_fmt", "yuv420p",
                "-c:a", "copy",
                @"D:\out.mkv",
            },
            arguments);
    }

    [Fact]
    public void H264WithExplicitTenBit_IsRejected()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX264,
            BitDepth = VideoBitDepthMode.Ten,
        };

        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(@"D:\in.mp4", @"D:\out.mp4", settings, Source(tenBit: true)));

        Assert.Contains("10bit", exception.Message);
    }

    [Fact]
    public void ProResInMp4_IsRejectedWithSuggestion()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.ProRes,
            Container = VideoContainer.Mp4,
        };

        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(@"D:\in.mov", @"D:\out.mp4", settings));

        Assert.Contains("MP4", exception.Message);
        Assert.Contains("Matroska", exception.Message);
    }

    [Fact]
    public void WebmWithAac_IsRejected()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.Vp9,
            Container = VideoContainer.Webm,
            Audio = VideoAudioMode.Aac192,
        };

        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.webm", settings));

        Assert.Contains("WebM", exception.Message);
    }

    [Fact]
    public void QualityOutsideZeroToFiftyOne_IsRejected()
    {
        var settings = new VideoSettings { Encoder = VideoEncoder.LibX265, Quality = 52 };

        Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(@"D:\in.mp4", @"D:\out.mp4", settings));
    }

    [Fact]
    public void EveryBrandPreset_BuildsAnArgvWithProgress()
    {
        foreach (var preset in VideoBrandPresets.All)
        {
            // The Custom preset carries “自动”, which the page resolves before building a job.
            var settings = AutoEncoderSelector.ResolveSettings(
                preset.Settings,
                new Dictionary<VideoEncoder, EncoderCapability>());

            var arguments = VideoJobBuilder.Build(Input, @"D:\Out\clip.mp4", settings, Source());

            Assert.Contains("-progress", arguments);
            Assert.Contains("pipe:1", arguments);
            Assert.Contains("-map", arguments);
            Assert.Contains("0:v:0", arguments);
        }
    }

    [Fact]
    public void BuildDefinition_CarriesBrandNameAndMediaKind()
    {
        var settings = VideoBrandPresets.Dji.Settings;

        var definition = VideoJobBuilder.BuildDefinition(Input, Output, settings, Source());

        Assert.Equal(MediaKind.Video, definition.MediaKind);
        Assert.Equal("大疆 DJI", definition.PresetName);
        Assert.Equal(VideoJobBuilder.Build(Input, Output, settings, Source()), definition.Arguments);
    }

    [Fact]
    public void CommandLinePreview_QuotesPathsAndArgumentsWithSpaces()
    {
        var text = FfmpegCommandLine.ToDisplayString(
            ["-i", @"D:\My Videos\a b.mp4", "-vf", "scale=1920:-2:flags=lanczos", "-y"]);

        Assert.Equal(
            "ffmpeg -i \"D:\\My Videos\\a b.mp4\" -vf scale=1920:-2:flags=lanczos -y",
            text);
    }

    [Fact]
    public void AutoBitDepthWithoutProbe_IsRejected()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            BitDepth = VideoBitDepthMode.Auto,
            Hdr = VideoHdrMode.Preserve,
        };

        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(@"D:\in.mp4", @"D:\out.mp4", settings));

        Assert.Contains("探测", exception.Message);
    }

    [Fact]
    public void AutoHdrWithoutProbe_IsRejected()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Auto,
        };

        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(@"D:\in.mp4", @"D:\out.mp4", settings));

        Assert.Contains("HDR", exception.Message);
    }

    [Fact]
    public void TonemapWithoutProbe_IsRejected()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.TonemapToSdr,
        };

        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(@"D:\in.mp4", @"D:\out.mp4", settings));

        Assert.Contains("HDR→SDR", exception.Message);
    }

    [Fact]
    public void TonemapOnUntaggedSource_UsesLibplacebo()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.TonemapToSdr,
            Audio = VideoAudioMode.Remove,
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.mkv", settings, Source(untagged: true));

        var filter = arguments[arguments.ToList().IndexOf("-vf") + 1];
        Assert.StartsWith("libplacebo=tonemapping=hable", filter);
        Assert.DoesNotContain("zscale", filter);
    }

    [Fact]
    public void WebmCopyWithAacSource_IsRejectedWithoutRecommendingCopy()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.Vp9,
            Container = VideoContainer.Webm,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Copy,
        };

        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(@"D:\in.mp4", @"D:\out.webm", settings, Source(audioCodec: "aac")));

        Assert.Contains("aac", exception.Message);
        Assert.Contains("Opus", exception.Message);
        Assert.DoesNotContain("复制原始音轨", exception.Message);
    }

    [Fact]
    public void WebmCopyWithOpusSource_KeepsCopy()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.Vp9,
            Container = VideoContainer.Webm,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Copy,
        };

        var arguments = VideoJobBuilder.Build(
            @"D:\in.mkv",
            @"D:\out.webm",
            settings,
            Source(audioCodec: "opus"));

        Assert.Contains("-c:a", arguments);
        Assert.Contains("copy", arguments);
    }

    [Fact]
    public void WebmCopyWithVideoOnlySource_IsAllowed()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.Vp9,
            Container = VideoContainer.Webm,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Copy,
        };

        var arguments = VideoJobBuilder.Build(
            @"D:\in.mkv",
            @"D:\out.webm",
            settings,
            Source(audioCodec: null));

        Assert.Contains("-c:a", arguments);
    }

    [Fact]
    public void OpusInMp4_IsRejected()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            Container = VideoContainer.Mp4,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Preserve,
            Audio = VideoAudioMode.Opus192,
        };

        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(@"D:\in.mp4", @"D:\out.mp4", settings, Source()));

        Assert.Contains("Opus", exception.Message);
    }

    [Fact]
    public void Av1QualityAbove51_IsAccepted()
    {
        var nvenc = new VideoSettings
        {
            Encoder = VideoEncoder.NvencAv1,
            Container = VideoContainer.Mkv,
            Quality = 60,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Preserve,
            Audio = VideoAudioMode.Copy,
        };
        var svt = nvenc with { Encoder = VideoEncoder.SvtAv1, Speed = VideoSpeed.Balanced };

        Assert.Contains("60", VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.mkv", nvenc, Source()));
        Assert.Contains("60", VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.mkv", svt, Source()));
    }

    private static MediaInfo Source(
        bool tenBit = false,
        bool hdr = false,
        string? audioCodec = null,
        bool untagged = false)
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
                Color: untagged
                    ? null
                    : hdr
                        ? new ColorInfo("tv", "bt2020nc", "smpte2084", "bt2020")
                        : new ColorInfo("tv", "bt709", "bt709", "bt709")),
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
