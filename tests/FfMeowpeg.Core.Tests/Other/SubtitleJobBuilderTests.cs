using FfMeowpeg.Core.Other;

namespace FfMeowpeg.Core.Tests.Other;

public sealed class SubtitleJobBuilderTests
{
    private static readonly string[] ProgressPrefix =
    [
        "-hide_banner", "-nostdin", "-y",
        "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
    ];

    [Fact]
    public void BuildConvert_ProducesSrtToAssArgvWithOffset()
    {
        const string input = @"C:\Media\字幕 01.srt";
        const string output = @"C:\Media\字幕 01.ass";

        var plan = new SubtitleJobBuilder().BuildConvert(
            input,
            output,
            SubtitleFormat.Ass,
            new SubtitleTiming { Offset = TimeSpan.FromSeconds(2.5) });

        Assert.Equal(output, plan.OutputPath);
        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-itsoffset", "2.5",
                "-i", input,
                "-map", "0:s:0",
                "-c:s", "ass",
                output,
            },
            plan.Arguments);
    }

    [Fact]
    public void BuildConvert_AppliesScaleThenShift()
    {
        // ffmpeg evaluates scale * (t + itsoffset); the builder divides the offset so the user-facing
        // semantics are scale * t + offset.
        var plan = new SubtitleJobBuilder().BuildConvert(
            "episode.srt",
            "episode.vtt",
            SubtitleFormat.WebVtt,
            new SubtitleTiming { Scale = 2, Offset = TimeSpan.FromSeconds(1.25) });

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-itsscale", "2", "-itsoffset", "0.625",
                "-i", "episode.srt",
                "-map", "0:s:0",
                "-c:s", "webvtt",
                "episode.vtt",
            },
            plan.Arguments);
    }

    [Fact]
    public void BuildTrim_UsesOutputSideWindowAndLetsFfmpegRebaseTheFirstKeptCue()
    {
        var plan = new SubtitleJobBuilder().BuildTrim(
            "movie.srt",
            "movie-part.srt",
            SubtitleFormat.SubRip,
            new SubtitleTrim(TimeSpan.FromSeconds(5.5), TimeSpan.FromSeconds(65.5)));

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", "movie.srt",
                "-ss", "5.5", "-to", "65.5",
                "-map", "0:s:0",
                "-c:s", "srt",
                "movie-part.srt",
            },
            plan.Arguments);
    }

    [Fact]
    public void BuildTrim_KeepsTheWindowOutOfTheInputOptions()
    {
        var plan = new SubtitleJobBuilder().BuildTrim(
            "movie.ass",
            "movie-part.ass",
            SubtitleFormat.Ass,
            new SubtitleTrim(TimeSpan.FromSeconds(5.5), TimeSpan.FromSeconds(65.5)));

        var arguments = plan.Arguments.ToArray();
        var inputIndex = Array.IndexOf(arguments, "-i");
        Assert.True(inputIndex > 0);
        Assert.DoesNotContain("-t", arguments);
        Assert.True(Array.IndexOf(arguments, "-ss") > inputIndex, "-ss must be an output option");
        Assert.True(Array.IndexOf(arguments, "-to") > inputIndex, "-to must be an output option");
        Assert.DoesNotContain("-output_ts_offset", arguments);
    }

    [Fact]
    public void BuildMerge_MapsEveryInputTrackAndTagsLanguageAndTitle()
    {
        var tracks = new[]
        {
            new SubtitleMergeTrack(@"C:\Subs\ch1.srt", 0, "chi", "简体中文"),
            new SubtitleMergeTrack(@"C:\Subs\ch2.ass", 2, "eng", "English"),
        };

        var plan = new SubtitleJobBuilder().BuildMerge(tracks, @"C:\Subs\merged.mkv", SubtitleFormat.Ass);

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"C:\Subs\ch1.srt",
                "-i", @"C:\Subs\ch2.ass",
                "-map", "0:s:0",
                "-map", "1:s:2",
                "-metadata:s:s:0", "language=chi",
                "-metadata:s:s:0", "title=简体中文",
                "-metadata:s:s:1", "language=eng",
                "-metadata:s:s:1", "title=English",
                "-c:s", "ass",
                @"C:\Subs\merged.mkv",
            },
            plan.Arguments);
    }

    [Fact]
    public void BuildMerge_RejectsWebVttAndSingleInputs()
    {
        var builder = new SubtitleJobBuilder();

        Assert.Throws<ArgumentException>(() => builder.BuildMerge(
            [new SubtitleMergeTrack("one.srt")],
            "merged.mkv"));

        Assert.Throws<ArgumentException>(() => builder.BuildMerge(
            [new SubtitleMergeTrack("one.srt"), new SubtitleMergeTrack("two.vtt")],
            "merged.mkv",
            SubtitleFormat.WebVtt));
    }

    [Fact]
    public void BuildConvert_RejectsMismatchedOutputExtensionAndInvalidTiming()
    {
        var builder = new SubtitleJobBuilder();

        Assert.Throws<ArgumentException>(() => builder.BuildConvert("in.srt", "out.ass", SubtitleFormat.WebVtt));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.BuildConvert(
            "in.srt",
            "out.srt",
            SubtitleFormat.SubRip,
            new SubtitleTiming { Scale = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.BuildConvert(
            "in.srt",
            "out.ass",
            SubtitleFormat.Ass,
            new SubtitleTiming { Offset = TimeSpan.FromSeconds(-1.25) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.BuildTrim(
            "in.srt",
            "out.srt",
            SubtitleFormat.SubRip,
            new SubtitleTrim(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5))));
    }

    [Fact]
    public void BuildConvert_StartsEveryCommandWithTheProgressProtocol()
    {
        var plan = new SubtitleJobBuilder().BuildConvert("a.srt", "a.vtt", SubtitleFormat.WebVtt);

        Assert.Equal(ProgressPrefix, plan.Arguments.Take(ProgressPrefix.Length));
        Assert.Equal("0:s:0", plan.Arguments[plan.Arguments.Count - 4]);
    }
}
