using FfMeowpeg.Core.Other;

namespace FfMeowpeg.Core.Tests.Other;

public sealed class MetadataJobBuilderTests
{
    [Fact]
    public void Build_RewritesTagsWhileKeepingMetadataAndChapters()
    {
        var plan = new MetadataJobBuilder().Build(
            @"C:\Media\in.mkv",
            @"C:\Media\in-tagged.mkv",
            new MetadataEditSettings
            {
                Entries =
                [
                    new MediaMetadataEntry("title", "新标题"),
                    new MediaMetadataEntry("artist", "Meow"),
                ],
            });

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"C:\Media\in.mkv",
                "-map", "0:v?", "-map", "0:a?", "-map", "0:s?",
                "-c", "copy",
                "-map_metadata", "0",
                "-map_chapters", "0",
                "-metadata", "title=新标题",
                "-metadata", "artist=Meow",
                @"C:\Media\in-tagged.mkv",
            },
            plan.Arguments);
    }

    [Fact]
    public void Build_ClearsExistingMetadataAndChapters()
    {
        var plan = new MetadataJobBuilder().Build(
            "in.mp4",
            "out.mp4",
            new MetadataEditSettings
            {
                ClearExisting = true,
                PreserveChapters = false,
                Entries = [new MediaMetadataEntry("title", string.Empty)],
            });

        Assert.Contains("-map_metadata", plan.Arguments);
        var metadataIndex = Array.IndexOf(plan.Arguments.ToArray(), "-map_metadata");
        Assert.Equal("-1", plan.Arguments[metadataIndex + 1]);
        var chaptersIndex = Array.IndexOf(plan.Arguments.ToArray(), "-map_chapters");
        Assert.Equal("-1", plan.Arguments[chaptersIndex + 1]);
        Assert.Contains("title=", plan.Arguments);
    }

    [Fact]
    public void Build_RejectsEmptyEditsDuplicateKeysAndKeysWithEquals()
    {
        var builder = new MetadataJobBuilder();

        Assert.Throws<ArgumentException>(() => builder.Build("in.mkv", "out.mkv", new MetadataEditSettings()));

        Assert.Throws<ArgumentException>(() => builder.Build(
            "in.mkv",
            "out.mkv",
            new MetadataEditSettings
            {
                Entries =
                [
                    new MediaMetadataEntry("title", "a"),
                    new MediaMetadataEntry("TITLE", "b"),
                ],
            }));

        Assert.Throws<ArgumentException>(() => builder.Build(
            "in.mkv",
            "out.mkv",
            new MetadataEditSettings { Entries = [new MediaMetadataEntry("bad=key", "value")] }));
    }
}
