using FfMeowpeg.Core.Other;

namespace FfMeowpeg.Core.Tests.Other;

public sealed class RepairJobBuilderTests
{
    [Fact]
    public void Build_RemuxModeRegeneratesTimestampsAndCopiesStreams()
    {
        var plan = new RepairJobBuilder().Build(
            @"C:\Broken\clip.mkv",
            @"C:\Broken\clip-fixed.mkv",
            new RepairSettings());

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-fflags", "+genpts+discardcorrupt",
                "-err_detect", "ignore_err",
                "-i", @"C:\Broken\clip.mkv",
                "-map", "0:v?", "-map", "0:a?", "-map", "0:s?",
                "-c", "copy",
                @"C:\Broken\clip-fixed.mkv",
            },
            plan.Arguments);
    }

    [Fact]
    public void Build_ReencodeModeUsesEncoderOptions()
    {
        var plan = new RepairJobBuilder().Build(
            "clip.mp4",
            "clip-fixed.mp4",
            new RepairSettings { Mode = RepairMode.Reencode, Crf = 28 });

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-fflags", "+genpts+discardcorrupt",
                "-err_detect", "ignore_err",
                "-i", "clip.mp4",
                "-map", "0:v?", "-map", "0:a?", "-map", "0:s?",
                "-c:v", "libx264",
                "-crf", "28",
                "-c:a", "aac",
                "-c:s", "copy",
                "clip-fixed.mp4",
            },
            plan.Arguments);
    }

    [Fact]
    public void Build_OnlyRebuildsTimestampsWhenCorruptPacketsAreKept()
    {
        var plan = new RepairJobBuilder().Build(
            "clip.ts",
            "clip.mkv",
            new RepairSettings { DiscardCorrupt = false });

        Assert.Contains("+genpts", plan.Arguments);
        Assert.DoesNotContain("+genpts+discardcorrupt", plan.Arguments);
        Assert.DoesNotContain("-err_detect", plan.Arguments);
    }

    [Fact]
    public void Build_OmitsToleranceFlagsWhenBothAreDisabled()
    {
        var plan = new RepairJobBuilder().Build(
            "clip.mkv",
            "clip-copy.mkv",
            new RepairSettings { RebuildTimestamps = false, DiscardCorrupt = false });

        Assert.DoesNotContain("-fflags", plan.Arguments);
        Assert.DoesNotContain("-err_detect", plan.Arguments);
        var copyIndex = Array.IndexOf(plan.Arguments.ToArray(), "-c");
        Assert.Equal("copy", plan.Arguments[copyIndex + 1]);
    }

    [Fact]
    public void Build_RejectsInvalidSettings()
    {
        var builder = new RepairJobBuilder();

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Build(
            "in.mkv",
            "out.mkv",
            new RepairSettings { Crf = -1 }));

        Assert.Throws<ArgumentException>(() => builder.Build(
            "in.mkv",
            "out.mkv",
            new RepairSettings { Mode = RepairMode.Reencode, VideoCodec = " " }));
    }
}
