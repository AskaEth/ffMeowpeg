using FfMeowpeg.Core.Other;

namespace FfMeowpeg.Core.Tests.Other;

public sealed class RemuxJobBuilderTests
{
    [Fact]
    public void Build_CopiesAllKindsAndEnablesFastStartForMp4()
    {
        // MP4 cannot carry text subtitle streams with -c copy, so the faststart case drops them.
        var plan = new RemuxJobBuilder().Build(
            @"C:\Media\in.mkv",
            @"C:\Media\out.mp4",
            new RemuxSettings { FastStart = true, KeepSubtitles = false });

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"C:\Media\in.mkv",
                "-map", "0:v?", "-map", "0:a?",
                "-c", "copy",
                "-map_metadata", "0",
                "-map_chapters", "0",
                "-movflags", "+faststart",
                @"C:\Media\out.mp4",
            },
            plan.Arguments);
    }

    [Fact]
    public void Build_DropsSubtitlesMetadataAndChapters()
    {
        var plan = new RemuxJobBuilder().Build(
            "in.mkv",
            "out.mkv",
            new RemuxSettings
            {
                KeepSubtitles = false,
                PreserveMetadata = false,
                PreserveChapters = false,
            });

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", "in.mkv",
                "-map", "0:v?", "-map", "0:a?",
                "-c", "copy",
                "-map_metadata", "-1",
                "-map_chapters", "-1",
                "out.mkv",
            },
            plan.Arguments);
    }

    [Fact]
    public void Build_MapsExplicitStreamIndexesInsteadOfWholeKinds()
    {
        var plan = new RemuxJobBuilder().Build(
            "sony.mp4",
            "sony-fixed.mp4",
            new RemuxSettings { StreamIndexes = [0, 2] });

        var arguments = plan.Arguments;
        var mapStart = Array.IndexOf(arguments.ToArray(), "-map");
        Assert.Equal(new[] { "-map", "0:0", "-map", "0:2" }, arguments.Skip(mapStart).Take(4));
        Assert.DoesNotContain("0:v?", arguments);
    }

    [Fact]
    public void Build_RejectsFastStartForNonMp4AndEmptySelections()
    {
        var builder = new RemuxJobBuilder();

        Assert.Throws<ArgumentException>(() => builder.Build(
            "in.mp4",
            "out.mkv",
            new RemuxSettings { FastStart = true }));

        Assert.Throws<ArgumentException>(() => builder.Build(
            "in.mp4",
            "out.mp4",
            new RemuxSettings { KeepVideo = false, KeepAudio = false, KeepSubtitles = false }));
    }

    [Fact]
    public void Build_RejectsTextSubtitlesMappedIntoMp4OrMov()
    {
        var builder = new RemuxJobBuilder();

        Assert.Throws<ArgumentException>(() => builder.Build(
            "in.mkv",
            "out.mp4",
            new RemuxSettings()));

        Assert.Throws<ArgumentException>(() => builder.Build(
            "in.mkv",
            "out.MOV",
            new RemuxSettings { KeepSubtitles = true }));

        // MKV still maps every kind, including subtitles.
        var plan = builder.Build("in.mkv", "out.mkv", new RemuxSettings());
        Assert.Contains("0:s?", plan.Arguments);
    }

    [Fact]
    public void Build_RejectsDuplicateOrNegativeStreamIndexes()
    {
        var builder = new RemuxJobBuilder();

        Assert.Throws<ArgumentException>(() => builder.Build(
            "in.mkv",
            "out.mkv",
            new RemuxSettings { StreamIndexes = [1, 1] }));

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Build(
            "in.mkv",
            "out.mkv",
            new RemuxSettings { StreamIndexes = [-1] }));
    }

    [Theory]
    [InlineData("out.mp4", true)]
    [InlineData("out.MOV", true)]
    [InlineData("out.mkv", false)]
    [InlineData("out.ts", false)]
    public void ContainerCatalog_KnowsWhichContainersSupportFastStart(string path, bool expected)
    {
        Assert.Equal(expected, RemuxContainerCatalog.SupportsFastStart(path));
    }
}
