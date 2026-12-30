using FfMeowpeg.Core.Audio;
using FfMeowpeg.Core.Other;
using FfMeowpeg.Core.Tests.SmokeSupport;
using Xunit.Abstractions;

namespace FfMeowpeg.Core.Tests.Smoke;

/// <summary>Real subtitle and muxing jobs: window trim, copy refusal into MP4, explicit maps and A/V merge.</summary>
[Collection(SmokeCollection.Name)]
public sealed class SubtitleAndMuxSmokeTests : SmokeTestBase
{
    private const string ThreeCues =
        "1\n00:00:00,500 --> 00:00:01,500\nfirst\n\n"
        + "2\n00:00:10,000 --> 00:00:11,000\nmiddle\n\n"
        + "3\n00:00:18,000 --> 00:00:19,000\nlast\n";

    private const string OneCue = "1\n00:00:00,500 --> 00:00:01,500\nline\n";

    public SubtitleAndMuxSmokeTests(ITestOutputHelper output)
        : base(output)
    {
    }

    /// <summary>
    /// Trimming must happen on the output side: an input-side <c>-ss</c>/<c>-t</c> only shifts a text
    /// subtitle stream and keeps every cue. The 5.5-15.5 s window therefore leaves exactly the 10 s cue,
    /// rebased to 4.5 s.
    /// </summary>
    [SmokeFact]
    public void SubtitleTrim_KeepsOnlyCuesInsideWindowAndRebasesToZero()
    {
        var source = Sources.Subtitle("trim.srt", ThreeCues);
        var output = WorkspacePath("trimmed.srt");
        var plan = new SubtitleJobBuilder().BuildTrim(
            source,
            output,
            SubtitleFormat.SubRip,
            new SubtitleTrim(TimeSpan.FromSeconds(5.5), TimeSpan.FromSeconds(15.5)));

        RunFfmpegOk("subtitle-trim", plan.Arguments);

        var text = File.ReadAllText(output);
        Assert.Contains("middle", text, StringComparison.Ordinal);
        Assert.DoesNotContain("first", text, StringComparison.Ordinal);
        Assert.DoesNotContain("last", text, StringComparison.Ordinal);

        using var document = ProbeJson("subtitle-packets", output, "packet=pts_time,duration_time");
        var packets = document.RootElement.GetProperty("packets").EnumerateArray().ToArray();
        Assert.Single(packets);
        Assert.InRange(RequireNumber(packets[0], "pts_time"), 4.3, 4.7);
    }

    /// <summary>
    /// MP4/MOV cannot store text subtitles copied with <c>-c copy</c>, so the builder has to reject the
    /// combination before ffmpeg runs. The same copy into MKV must keep the track.
    /// </summary>
    [SmokeFact]
    public void SubtitleCopyIntoMp4_IsRejectedWhileMkvKeepsTheTrack()
    {
        var source = Sources.Subtitle("copy.srt", OneCue);
        var mkv = WorkspacePath("subs.mkv");
        RunFfmpegOk(
            "mkv-from-srt",
            ["-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-i", source, "-c:s", "srt", mkv]);

        var rejected = Assert.Throws<ArgumentException>(
            () => new RemuxJobBuilder().Build(mkv, WorkspacePath("subs.mp4"), new RemuxSettings()));
        Assert.Contains("MP4", rejected.Message, StringComparison.Ordinal);

        var copied = WorkspacePath("subs-copy.mkv");
        RunFfmpegOk("subtitle-copy-mkv", new RemuxJobBuilder().Build(mkv, copied, new RemuxSettings()).Arguments);

        using var document = ProbeJson("subtitle-copy-probe", copied, "stream=codec_type,codec_name");
        Assert.Contains(
            FfprobeJson.Streams(document),
            stream => FfprobeJson.Text(stream, "codec_type") == "subtitle");
    }

    /// <summary>The remux maps video and audio explicitly, so the source's <c>tmcd</c> stream never reaches the muxer.</summary>
    [SmokeFact]
    public void Remux_ExplicitMapsDropTimecodeStream()
    {
        var source = Sources.TmcdVideo();
        var output = WorkspacePath("remuxed.mkv");
        RunFfmpegOk("remux-tmcd", new RemuxJobBuilder().Build(source, output, new RemuxSettings()).Arguments);

        using var document = ProbeJson("probe-remux", output, "stream=codec_type,codec_name");
        var streams = FfprobeJson.Streams(document);
        Assert.Equal(2, streams.Count);
        Assert.DoesNotContain(streams, stream => FfprobeJson.Text(stream, "codec_type") == "data");
        Assert.Contains(streams, stream => FfprobeJson.Text(stream, "codec_name") == "h264");
        Assert.Contains(streams, stream => FfprobeJson.Text(stream, "codec_name") == "aac");
        AssertDuration("remux-duration", output, 2);
    }

    /// <summary>Replacing the audio track copies the video stream untouched and <c>-shortest</c> bounds the output.</summary>
    [SmokeFact]
    public void MergeWithVideo_CopiesVideoAndReplacesAudio()
    {
        var video = Sources.Video(2);
        var audio = Sources.Wave(6);
        var output = WorkspacePath("merged.mp4");
        var plan = new AudioJobBuilder().BuildMergeWithVideo(
            video,
            audio,
            output,
            new AudioSettings { Format = AudioFormat.Aac, BitrateKbps = 160 });

        RunFfmpegOk("merge-with-video", plan.Arguments);

        using var document = ProbeJson("probe-merged", output, "stream=codec_type,codec_name:format=duration");
        Assert.Equal("h264", FfprobeJson.Text(FfprobeJson.RequireStream(document, "video"), "codec_name"));
        Assert.Equal("aac", FfprobeJson.Text(FfprobeJson.RequireStream(document, "audio"), "codec_name"));
        Assert.InRange(RequireNumber(FfprobeJson.RequireFormat(document), "duration"), 1.75, 2.25);
    }
}
