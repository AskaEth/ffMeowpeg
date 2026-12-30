using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Tests.SmokeSupport;
using FfMeowpeg.Core.Video;
using Xunit.Abstractions;

namespace FfMeowpeg.Core.Tests.Video;

/// <summary>
/// Real encodes for the advanced-option path. The x265 case exercises the whole stack on CPU; the NVENC
/// case proves the hardware private-parameter mapping and is skipped when no driver is available.
/// </summary>
[Collection(SmokeCollection.Name)]
public sealed class VideoAdvancedSmokeTests : SmokeTestBase
{
    public VideoAdvancedSmokeTests(ITestOutputHelper output)
        : base(output)
    {
    }

    [SmokeFact]
    public void X265_AdvancedGopBframesPrivateParamsAndExtraArguments_EncodeRealClip()
    {
        var source = Sources.Video();
        var media = ProbeMedia(source);
        var output = WorkspacePath("x265-advanced.mp4");
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            Speed = VideoSpeed.Fast,
            Quality = 30,
            Container = VideoContainer.Mp4,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Auto,
            Audio = VideoAudioMode.Aac192,
            Advanced = new VideoAdvancedSettings
            {
                GopFrames = 50,
                BFrames = 3,
                ReferenceFrames = 4,
                LookaheadFrames = 20,
                MaxBitrateKbps = 2000,
                BufferSizeKbps = 4000,
                EncoderPrivateParameters = "psy-rd=1.0:aq-mode=3",
                ExtraVideoFilters = "hflip",
                ExtraArguments = "-metadata \"comment=advanced smoke\"",
            },
        };

        RunFfmpegOk("encode-x265-advanced", VideoJobBuilder.Build(source, output, settings, media));

        using var document = ProbeJson("probe-x265-advanced", output, "stream=codec_type,codec_name,pix_fmt:format=duration");
        var video = FfprobeJson.RequireStream(document, "video");
        Assert.Equal("hevc", FfprobeJson.Text(video, "codec_name"));
        Assert.Equal("yuv420p", FfprobeJson.Text(video, "pix_fmt"));
        AssertDuration("duration-x265-advanced", output, 2);
        Assert.Equal("advanced smoke", ProbeValue("tag-x265-advanced", output, "format_tags=comment"));
    }

    [SmokeFact(SmokeRequirement.NvencHevc)]
    public void Nvenc_PrivateParameters_EncodeRealClip()
    {
        var source = Sources.Video();
        var output = WorkspacePath("nvenc-private.mp4");
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.NvencHevc,
            Speed = VideoSpeed.Fast,
            Quality = 28,
            Container = VideoContainer.Mp4,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Auto,
            Audio = VideoAudioMode.Aac192,
            Advanced = new VideoAdvancedSettings
            {
                EncoderPrivateParameters = "temporal-aq=1:surfaces=8",
            },
        };

        RunFfmpegOk("encode-nvenc-private", VideoJobBuilder.Build(source, output, settings, ProbeMedia(source)));

        using var document = ProbeJson("probe-nvenc-private", output, "stream=codec_type,codec_name:format=duration");
        var video = FfprobeJson.RequireStream(document, "video");
        Assert.Equal("hevc", FfprobeJson.Text(video, "codec_name"));
        AssertDuration("duration-nvenc-private", output, 2);
    }
}
