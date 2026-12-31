using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Video;

namespace FfMeowpeg.Core.Tests.Video;

public sealed class VideoAdvancedOptionsTests
{
    private const string Input = @"D:\Media\clip.mp4";
    private const string Output = @"D:\Out\clip_ffmeowpeg.mp4";

    [Fact]
    public void X265AllAdvancedFields_AreAppliedInDocumentedOrder()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            Speed = VideoSpeed.Balanced,
            Quality = 24,
            Container = VideoContainer.Mp4,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Auto,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings
            {
                GopFrames = 120,
                BFrames = 4,
                ReferenceFrames = 6,
                LookaheadFrames = 40,
                MaxBitrateKbps = 20000,
                BufferSizeKbps = 40000,
                Profile = "main10",
                Level = "4.1",
                PixelFormat = "yuv420p10le",
                EncoderPrivateParameters = "psy-rd=1.5:aq-mode=3",
                ExtraVideoFilters = "hflip",
                ExtraArguments = "-metadata \"comment=advanced run\"",
            },
        };

        var arguments = VideoJobBuilder.Build(Input, Output, settings, Source());

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", Input,
                "-map", "0:V:0", "-map", "0:a:0?",
                "-c:v", "libx265", "-preset", "medium", "-crf", "24",
                "-pix_fmt", "yuv420p",
                "-x265-params", "psy-rd=1.5:aq-mode=3:rc-lookahead=40:log-level=error",
                "-g", "120", "-bf", "4", "-refs", "6",
                "-maxrate", "20000k", "-bufsize", "40000k",
                "-profile:v", "main10", "-level", "4.1", "-pix_fmt", "yuv420p10le",
                "-vf", "hflip",
                "-c:a", "copy",
                "-movflags", "+faststart", "-tag:v", "hvc1",
                "-metadata", "comment=advanced run",
                Output,
            },
            arguments);
        Assert.Equal(1, arguments.Count(argument => argument == "-x265-params"));
    }

    [Fact]
    public void X265PrivateParameters_MergeWithHdrColourAndLogLevelWithoutLosingHdr()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Preserve,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings
            {
                EncoderPrivateParameters = "colorprim=bt709:psy-rd=1.0",
            },
        };

        var arguments = VideoJobBuilder.Build(Input, Output, settings);

        var index = arguments.ToList().IndexOf("-x265-params");
        Assert.True(index >= 0);
        Assert.Equal(
            "psy-rd=1.0:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc:log-level=error",
            arguments[index + 1]);
    }

    [Fact]
    public void X265UserLogLevelAndLookahead_AreOverriddenByStructuredValues()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Preserve,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings
            {
                LookaheadFrames = 30,
                EncoderPrivateParameters = "psy-rd=1.0:log-level=debug:rc-lookahead=99",
            },
        };

        var arguments = VideoJobBuilder.Build(Input, Output, settings);

        var index = arguments.ToList().IndexOf("-x265-params");
        Assert.True(index >= 0);
        Assert.Equal(
            "psy-rd=1.0:rc-lookahead=30:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc:log-level=error",
            arguments[index + 1]);
    }

    [Fact]
    public void X264PrivateParameters_MergeWithHdrColourWhenHdrIsPreserved()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX264,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Preserve,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings
            {
                EncoderPrivateParameters = "keyint=48:min-keyint=24",
            },
        };

        var arguments = VideoJobBuilder.Build(Input, Output, settings);

        var index = arguments.ToList().IndexOf("-x264-params");
        Assert.True(index >= 0);
        Assert.Equal(
            "keyint=48:min-keyint=24:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc",
            arguments[index + 1]);
    }

    [Fact]
    public void X264PrivateParameters_AreEmittedWithoutHdrSignalling()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX264,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Auto,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings
            {
                EncoderPrivateParameters = "keyint=48",
            },
        };

        var arguments = VideoJobBuilder.Build(Input, Output, settings, Source());

        var index = arguments.ToList().IndexOf("-x264-params");
        Assert.True(index >= 0);
        Assert.Equal("keyint=48", arguments[index + 1]);
    }

    [Fact]
    public void SvtAv1PrivateParameters_UseSvtAv1Params()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.SvtAv1,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Auto,
            Container = VideoContainer.Mkv,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings
            {
                EncoderPrivateParameters = "tile-rows=1:keyint=120",
            },
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.mkv", settings, Source());

        var index = arguments.ToList().IndexOf("-svtav1-params");
        Assert.True(index >= 0);
        Assert.Equal("tile-rows=1:keyint=120", arguments[index + 1]);
    }

    [Fact]
    public void NvencPrivateParameters_BecomeIndividualOptionsAndKeepColonsInValues()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.NvencHevc,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Auto,
            Container = VideoContainer.Mp4,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings
            {
                EncoderPrivateParameters = "temporal-aq=1:surfaces=8:tuning-info=a:b",
            },
        };

        var arguments = VideoJobBuilder.Build(Input, Output, settings, Source());

        var list = arguments.ToList();
        var index = list.IndexOf("-temporal-aq");
        Assert.True(index >= 0);
        Assert.Equal("1", list[index + 1]);
        Assert.Equal("-surfaces", list[index + 2]);
        Assert.Equal("8", list[index + 3]);
        Assert.Equal("-tuning-info", list[index + 4]);
        Assert.Equal("a:b", list[index + 5]);
    }

    [Theory]
    [InlineData(VideoEncoder.LibX264, "-rc-lookahead")]
    [InlineData(VideoEncoder.NvencHevc, "-rc-lookahead")]
    [InlineData(VideoEncoder.AmfHevc, "-pa_lookahead_buffer_depth")]
    [InlineData(VideoEncoder.SvtAv1, "-la_depth")]
    [InlineData(VideoEncoder.Vp9, "-lag-in-frames")]
    public void Lookahead_UsesTheEncoderSpecificOption(VideoEncoder encoder, string option)
    {
        var settings = new VideoSettings
        {
            Encoder = encoder,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Auto,
            Container = VideoContainer.Mkv,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings { LookaheadFrames = 32 },
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.mkv", settings, Source());

        var index = arguments.ToList().IndexOf(option);
        Assert.True(index >= 0);
        Assert.Equal("32", arguments[index + 1]);
    }

    [Fact]
    public void QsvLookahead_EnablesTheModeAndSetsTheDepth()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.QsvHevc,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Auto,
            Container = VideoContainer.Mkv,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings { LookaheadFrames = 32 },
        };

        var arguments = VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.mkv", settings, Source());

        var list = arguments.ToList();
        var index = list.IndexOf("-look_ahead");
        Assert.True(index >= 0);
        Assert.Equal("1", list[index + 1]);
        Assert.Equal("-look_ahead_depth", list[index + 2]);
        Assert.Equal("32", list[index + 3]);
    }

    [Theory]
    [InlineData(VideoEncoder.ProRes)]
    [InlineData(VideoEncoder.DnxHr)]
    [InlineData(VideoEncoder.Ffv1)]
    public void Lookahead_OnIntraOnlyEncoder_IsRejected(VideoEncoder encoder)
    {
        var settings = new VideoSettings
        {
            Encoder = encoder,
            BitDepth = VideoBitDepthMode.Eight,
            Container = VideoContainer.Mkv,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings { LookaheadFrames = 8 },
        };

        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.mkv", settings));

        Assert.Contains("lookahead", exception.Message);
    }

    [Fact]
    public void ExtraVideoFilters_AppendToTheStandardChain()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Auto,
            Denoise = VideoDenoise.Light,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings
            {
                ExtraVideoFilters = ", hflip ,",
            },
        };

        var arguments = VideoJobBuilder.Build(Input, Output, settings, Source());

        var index = arguments.ToList().IndexOf("-vf");
        Assert.True(index >= 0);
        Assert.Equal("hqdn3d=2:1.5:3:2.25,hflip", arguments[index + 1]);
    }

    [Fact]
    public void ExtraVideoFilters_WithoutStandardFilters_IsTheWholeChain()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Auto,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings
            {
                ExtraVideoFilters = "hflip",
            },
        };

        var arguments = VideoJobBuilder.Build(Input, Output, settings, Source());

        var index = arguments.ToList().IndexOf("-vf");
        Assert.True(index >= 0);
        Assert.Equal("hflip", arguments[index + 1]);
    }

    [Fact]
    public void ExtraArguments_AreInsertedAfterContainerOptionsAndBeforeTheOutputPath()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Auto,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings
            {
                ExtraArguments = "-metadata \"comment=hello world\"",
            },
        };

        var arguments = VideoJobBuilder.Build(Input, Output, settings, Source());

        var list = arguments.ToList();
        Assert.Equal(Output, list[^1]);
        Assert.Equal("-metadata", list[^3]);
        Assert.Equal("comment=hello world", list[^2]);
    }

    [Fact]
    public void BuildDefinition_CarriesTheSameAdvancedArgumentsAsThePreview()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Auto,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings
            {
                GopFrames = 60,
                ExtraArguments = "-metadata comment=definition",
            },
        };

        var definition = VideoJobBuilder.BuildDefinition(Input, Output, settings, Source());

        Assert.Equal(VideoJobBuilder.Build(Input, Output, settings, Source()), definition.Arguments);
        Assert.Contains("60", definition.Arguments);
        Assert.Contains("comment=definition", definition.Arguments);
    }

    [Theory]
    [InlineData("-i")]
    [InlineData("-y")]
    [InlineData("-progress")]
    [InlineData("-nostdin")]
    public void ExtraArguments_RejectProtocolBreakingOptions(string token)
    {
        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoExtraArguments.Parse(token, Input, Output));

        Assert.Contains(token, exception.Message);
    }

    [Fact]
    public void ExtraArguments_RejectABareOutputPath()
    {
        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoExtraArguments.Parse(Output, Input, Output));

        Assert.Contains("路径", exception.Message);
    }

    [Fact]
    public void ExtraArguments_RejectABareTokenThatIsNotAnOptionValue()
    {
        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoExtraArguments.Parse("-tune film stray", Input, Output));

        Assert.Contains("裸参数", exception.Message);
    }

    [Theory]
    [InlineData("-an")]
    [InlineData("-vn")]
    [InlineData("-shortest")]
    [InlineData("-sn")]
    public void ExtraArguments_RejectABarePathAfterAFlagThatTakesNoValue(string flag)
    {
        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoExtraArguments.Parse($"{flag} D:\\x\\extra.mp4", Input, Output));

        Assert.Contains("裸参数", exception.Message);
    }

    [Theory]
    [InlineData("-")]
    [InlineData("-f null -")]
    [InlineData("-metadata -")]
    public void ExtraArguments_RejectALoneDashAnywhere(string text)
    {
        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoExtraArguments.Parse(text, Input, Output));

        Assert.Contains("输出路径", exception.Message);
    }

    [Theory]
    [InlineData("--")]
    [InlineData("-- -extra.mp4")]
    [InlineData("-- -a.mp4 -b.mkv")]
    public void ExtraArguments_RejectEndOfOptionsMarkerAnywhere(string text)
    {
        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoExtraArguments.Parse(text, Input, Output));

        Assert.Contains("--", exception.Message);
    }

    [Fact]
    public void ExtraArguments_AllowDashlessFormatAndPreambleOptions()
    {
        var tokens = VideoExtraArguments.Parse(
            "-f null -loglevel warning -stats_period 1",
            Input,
            Output);

        Assert.Equal(
            new[] { "-f", "null", "-loglevel", "warning", "-stats_period", "1" },
            tokens);
    }

    [Fact]
    public void ExtraArguments_AllowIndependentFlagsWithoutValues()
    {
        var tokens = VideoExtraArguments.Parse("-an -vn", Input, Output);

        Assert.Equal(new[] { "-an", "-vn" }, tokens);
    }

    [Fact]
    public void ExtraArguments_AllowSeparatedValuesForKnownOptions()
    {
        var tokens = VideoExtraArguments.Parse(
            "-metadata title=foo -movflags +faststart -x265-params \"psy-rd=1.0:aq-mode=3\" -tune film",
            Input,
            Output);

        Assert.Equal(
            new[]
            {
                "-metadata", "title=foo", "-movflags", "+faststart",
                "-x265-params", "psy-rd=1.0:aq-mode=3", "-tune", "film",
            },
            tokens);
    }

    [Fact]
    public void ExtraArguments_RejectSeparatedValueForAnUnknownOption()
    {
        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoExtraArguments.Parse("-frobnicate value", Input, Output));

        Assert.Contains("裸参数", exception.Message);
    }

    [Fact]
    public void ExtraArguments_TokenizeQuotesWhitespaceAndEscapes()
    {
        Assert.Equal(
            new[] { "-x265-params", "psy-rd=1.0:aq-mode=3", "-tune", "film" },
            VideoExtraArguments.Tokenize("-x265-params \"psy-rd=1.0:aq-mode=3\" -tune film"));

        Assert.Equal(
            new[] { "-metadata", "comment=hello world" },
            VideoExtraArguments.Tokenize("-metadata 'comment=hello world'"));

        Assert.Equal(
            new[] { "-metadata", "comment=hello world" },
            VideoExtraArguments.Tokenize(@"-metadata comment=hello\ world"));

        Assert.Equal(
            new[] { @"C:\media\clip.mp4" },
            VideoExtraArguments.Tokenize(@"C:\media\clip.mp4"));
    }

    [Fact]
    public void ExtraArguments_UnterminatedQuote_IsRejected()
    {
        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoExtraArguments.Tokenize("-metadata \"comment=missing"));

        Assert.Contains("引号未闭合", exception.Message);
    }

    [Fact]
    public void ExtraArguments_DoNotRequireAPathWhenOnlyValidatingOptions()
    {
        var tokens = VideoExtraArguments.Parse("-metadata \"comment=hello world\" -tune film");

        Assert.Equal(
            new[] { "-metadata", "comment=hello world", "-tune", "film" },
            tokens);
    }

    [Theory]
    [InlineData(VideoEncoder.ProRes)]
    [InlineData(VideoEncoder.DnxHr)]
    [InlineData(VideoEncoder.Ffv1)]
    [InlineData(VideoEncoder.Vp9)]
    public void EncoderPrivateParameters_OnUnsupportedEncoder_AreRejected(VideoEncoder encoder)
    {
        var settings = new VideoSettings
        {
            Encoder = encoder,
            BitDepth = VideoBitDepthMode.Eight,
            Container = VideoContainer.Mkv,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings
            {
                EncoderPrivateParameters = "key=value",
            },
        };

        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(@"D:\in.mkv", @"D:\out.mkv", settings));

        Assert.Contains("不支持编码器私有参数", exception.Message);
    }

    [Fact]
    public void EncoderPrivateParameters_WithoutAnEqualsSign_AreRejected()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Preserve,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings
            {
                EncoderPrivateParameters = "psy-rd",
            },
        };

        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(Input, Output, settings));

        Assert.Contains("key=value", exception.Message);
    }

    [Fact]
    public void HardwarePrivateParameters_CannotGenerateForbiddenOptions()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.NvencHevc,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Auto,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings
            {
                EncoderPrivateParameters = "i=1",
            },
        };

        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoJobBuilder.Build(Input, Output, settings, Source()));

        Assert.Contains("-i", exception.Message);
    }

    [Fact]
    public void NegativeAdvancedNumbers_AreRejected()
    {
        var invalid = new VideoAdvancedSettings[]
        {
            new() { GopFrames = -1 },
            new() { BFrames = -1 },
            new() { ReferenceFrames = -1 },
            new() { LookaheadFrames = -1 },
            new() { MaxBitrateKbps = 0 },
            new() { MaxBitrateKbps = -1 },
            new() { BufferSizeKbps = 0 },
            new() { BufferSizeKbps = -1 },
        };

        foreach (var advanced in invalid)
        {
            var settings = new VideoSettings
            {
                Encoder = VideoEncoder.LibX265,
                BitDepth = VideoBitDepthMode.Eight,
                Hdr = VideoHdrMode.Preserve,
                Audio = VideoAudioMode.Copy,
                Advanced = advanced,
            };

            Assert.Throws<VideoConfigurationException>(
                () => VideoJobBuilder.Build(Input, Output, settings));
        }
    }

    [Fact]
    public void ZeroGopBframesAndReferences_AreExplicitOverrides()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Preserve,
            Audio = VideoAudioMode.Copy,
            Advanced = new VideoAdvancedSettings
            {
                GopFrames = 0,
                BFrames = 0,
                ReferenceFrames = 0,
            },
        };

        var arguments = VideoJobBuilder.Build(Input, Output, settings);

        var list = arguments.ToList();
        var index = list.IndexOf("-g");
        Assert.True(index >= 0);
        Assert.Equal("0", list[index + 1]);
        Assert.Equal("-bf", list[index + 2]);
        Assert.Equal("0", list[index + 3]);
        Assert.Equal("-refs", list[index + 4]);
        Assert.Equal("0", list[index + 5]);
    }

    private static MediaInfo Source() => new(
        "source.mp4",
        "mov,mp4,m4a,3gp,3g2,mj2",
        Duration: TimeSpan.FromSeconds(10),
        Streams: new List<MediaStreamInfo>
        {
            new(
                0,
                MediaStreamKind.Video,
                "hevc",
                Width: 1920,
                Height: 1080,
                BitDepth: 8,
                PixelFormat: "yuv420p",
                Color: new ColorInfo("tv", "bt709", "bt709", "bt709")),
            new(1, MediaStreamKind.Audio, "aac"),
        });
}
