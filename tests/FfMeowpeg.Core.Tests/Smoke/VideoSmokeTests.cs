using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Tests.SmokeSupport;
using FfMeowpeg.Core.Video;
using Xunit.Abstractions;

namespace FfMeowpeg.Core.Tests.Smoke;

/// <summary>
/// Real encodes for the video builder's key paths. Every case generates its source with lavfi, runs the
/// builder's exact argv, and reads the result back with ffprobe.
/// </summary>
[Collection(SmokeCollection.Name)]
public sealed class VideoSmokeTests : SmokeTestBase
{
    private const string StreamProbe = "stream=codec_type,codec_name,codec_tag_string,profile,pix_fmt:format=duration";

    public VideoSmokeTests(ITestOutputHelper output)
        : base(output)
    {
    }

    /// <summary>
    /// The Sony case: the source carries a <c>tmcd</c> data stream that <c>-map 0</c> makes the MP4 muxer
    /// reject, so the explicit <c>-map 0:v:0 -map 0:a:0?</c> has to drop it and still produce hvc1 HEVC.
    /// </summary>
    [SmokeFact]
    public void X265_SonyTimecodeSource_DropsTimecodeAndWritesHvc1Hevc()
    {
        var source = Sources.TmcdVideo();
        var media = ProbeMedia(source);
        Assert.Contains(media.Streams ?? [], stream => stream.Kind == MediaStreamKind.Data);

        var output = WorkspacePath("sony-x265.mp4");
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            Speed = VideoSpeed.Fast,
            Quality = 28,
            Container = VideoContainer.Mp4,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Aac192,
        };

        RunFfmpegOk("encode-x265-tmcd", VideoJobBuilder.Build(source, output, settings, media));

        using var document = ProbeJson("probe-x265", output, StreamProbe);
        var streams = FfprobeJson.Streams(document);

        // The mov muxer re-creates a tmcd track from the preserved "timecode" tag, so the output may hold
        // three streams. The point of the case is that the plan maps video and audio one by one: a plain
        // -map 0 would fail on the source's own tmcd stream before writing a single frame.
        Assert.Single(streams, stream => FfprobeJson.Text(stream, "codec_type") == "video");
        Assert.Single(streams, stream => FfprobeJson.Text(stream, "codec_type") == "audio");
        Assert.DoesNotContain(
            streams,
            stream => FfprobeJson.Text(stream, "codec_type") is "subtitle" or "attachment");

        var video = FfprobeJson.RequireStream(document, "video");
        Assert.Equal("hevc", FfprobeJson.Text(video, "codec_name"));
        Assert.Equal("hvc1", FfprobeJson.Text(video, "codec_tag_string"));
        Assert.Equal("Main", FfprobeJson.Text(video, "profile"));
        Assert.Equal("yuv420p", FfprobeJson.Text(video, "pix_fmt"));

        var audio = FfprobeJson.RequireStream(document, "audio");
        Assert.Equal("aac", FfprobeJson.Text(audio, "codec_name"));

        var duration = FfprobeJson.Number(FfprobeJson.RequireFormat(document), "duration");
        Assert.NotNull(duration);
        Assert.InRange(duration!.Value, 1.75, 2.25);
    }

    /// <summary>NVENC is hardware-dependent: without a working driver the case is skipped, never failed.</summary>
    [SmokeFact(SmokeRequirement.NvencHevc)]
    public void NvencHevc_EncodesShortClipToMp4()
    {
        var source = Sources.Video();
        var output = WorkspacePath("nvenc-hevc.mp4");
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.NvencHevc,
            Speed = VideoSpeed.Fast,
            Quality = 28,
            Container = VideoContainer.Mp4,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Aac192,
        };

        RunFfmpegOk("encode-nvenc-hevc", VideoJobBuilder.Build(source, output, settings, ProbeMedia(source)));

        using var document = ProbeJson("probe-nvenc-hevc", output, StreamProbe);
        var video = FfprobeJson.RequireStream(document, "video");
        Assert.Equal("hevc", FfprobeJson.Text(video, "codec_name"));
        Assert.StartsWith("Main", FfprobeJson.Text(video, "profile"));
        Assert.Equal("yuv420p", FfprobeJson.Text(video, "pix_fmt"));
        Assert.Equal("hvc1", FfprobeJson.Text(video, "codec_tag_string"));
        AssertDuration("duration-nvenc-hevc", output, 2);
    }

    /// <summary>AMF (AMD) encodes through the CQP recipe the builder emits; skipped when the GPU cannot run it.</summary>
    [SmokeFact(SmokeRequirement.AmfHevc)]
    public void AmfHevc_EncodesShortClipToMp4()
    {
        var source = Sources.Video();
        var output = WorkspacePath("amf-hevc.mp4");
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.AmfHevc,
            Speed = VideoSpeed.Fast,
            Quality = 28,
            Container = VideoContainer.Mp4,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Aac192,
        };

        RunFfmpegOk("encode-amf-hevc", VideoJobBuilder.Build(source, output, settings, ProbeMedia(source)));

        using var document = ProbeJson("probe-amf-hevc", output, StreamProbe);
        var video = FfprobeJson.RequireStream(document, "video");
        Assert.Equal("hevc", FfprobeJson.Text(video, "codec_name"));
        Assert.StartsWith("Main", FfprobeJson.Text(video, "profile"));
        Assert.Equal("yuv420p", FfprobeJson.Text(video, "pix_fmt"));
        Assert.Equal("hvc1", FfprobeJson.Text(video, "codec_tag_string"));
        AssertDuration("duration-amf-hevc", output, 2);
    }

    [SmokeFact]
    public void SvtAv1_EncodesShortClipToMp4()
    {
        var source = Sources.Video();
        var output = WorkspacePath("svt-av1.mp4");
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.SvtAv1,
            Speed = VideoSpeed.Fast,
            Quality = 40,
            Container = VideoContainer.Mp4,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Aac192,
        };

        RunFfmpegOk("encode-svt-av1", VideoJobBuilder.Build(source, output, settings, ProbeMedia(source)));

        using var document = ProbeJson("probe-svt-av1", output, StreamProbe);
        var video = FfprobeJson.RequireStream(document, "video");
        Assert.Equal("av1", FfprobeJson.Text(video, "codec_name"));
        Assert.Equal("Main", FfprobeJson.Text(video, "profile"));
        Assert.Equal("yuv420p", FfprobeJson.Text(video, "pix_fmt"));

        var duration = FfprobeJson.Number(FfprobeJson.RequireFormat(document), "duration");
        Assert.NotNull(duration);
        Assert.InRange(duration!.Value, 1.75, 2.25);
    }

    [SmokeFact]
    public void ProRes_EncodesShortClipToMov()
    {
        var source = Sources.Video();
        var output = WorkspacePath("prores.mov");
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.ProRes,
            Container = VideoContainer.Mov,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Aac192,
        };

        RunFfmpegOk("encode-prores", VideoJobBuilder.Build(source, output, settings, ProbeMedia(source)));

        using var document = ProbeJson("probe-prores", output, StreamProbe);
        var video = FfprobeJson.RequireStream(document, "video");
        Assert.Equal("prores", FfprobeJson.Text(video, "codec_name"));
        Assert.Equal("HQ", FfprobeJson.Text(video, "profile"));
        Assert.Equal("yuv422p10le", FfprobeJson.Text(video, "pix_fmt"));
        AssertDuration("duration-prores", output, 2);
    }
}
