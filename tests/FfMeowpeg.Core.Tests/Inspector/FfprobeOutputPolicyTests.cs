using FfMeowpeg.Core.Diagnostics;

namespace FfMeowpeg.Core.Tests.Inspector;

public sealed class FfprobeOutputPolicyTests
{
    [Theory]
    [InlineData(null, FfprobeStdoutKind.Empty)]
    [InlineData("", FfprobeStdoutKind.Empty)]
    [InlineData("   \r\n\t", FfprobeStdoutKind.Empty)]
    [InlineData("{\n", FfprobeStdoutKind.InvalidJson)]
    [InlineData("not json at all", FfprobeStdoutKind.InvalidJson)]
    [InlineData("[]", FfprobeStdoutKind.InvalidJson)]
    [InlineData("\"text\"", FfprobeStdoutKind.InvalidJson)]
    [InlineData("{}", FfprobeStdoutKind.JsonObject)]
    [InlineData("{ \"error\": { \"code\": -2 } }", FfprobeStdoutKind.JsonObject)]
    public void ClassifyStdout_JudgesStdoutIndependentlyOfTheExitCode(string? stdout, FfprobeStdoutKind expected) =>
        Assert.Equal(expected, FfprobeOutputPolicy.ClassifyStdout(stdout));

    [Fact]
    public void ComposeDiagnostics_AddsTheTranslatedReasonAndTheOffendingLine()
    {
        var diagnostics = FfprobeOutputPolicy.ComposeDiagnostics(
            ["ffprobe error -1094995529: Invalid data found when processing input"],
            1,
            "[mov,mp4,m4a,3gp,3g2,mj2 @ 0x1] moov atom not found\n");

        Assert.Contains(diagnostics, text => text.Contains("ffprobe 退出码 1"));
        Assert.Contains(diagnostics, text => text.Contains("视频索引缺失"));
        Assert.Contains(diagnostics, text => text.Contains("moov atom not found"));
        Assert.Equal(diagnostics.Count, diagnostics.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void ComposeDiagnostics_DoesNotDuplicateAnErrorAlreadyInTheDocument()
    {
        var diagnostics = FfprobeOutputPolicy.ComposeDiagnostics(
            ["ffprobe error -2: moov atom not found"],
            1,
            "moov atom not found\n");

        var matching = diagnostics.Count(text => text.Contains("moov atom not found"));
        Assert.Equal(1, matching);
    }

    [Fact]
    public void ComposeDiagnostics_KeepsTheFirstStderrLineForASuccessfulRun()
    {
        var diagnostics = FfprobeOutputPolicy.ComposeDiagnostics(
            [],
            0,
            "[mov,mp4,m4a,3gp,3g2,mj2 @ 0x1] stream 0, offset 0x1029d: partial file\n");

        Assert.Contains(diagnostics, text => text.Contains("partial file"));
    }

    [Fact]
    public void ComposeDiagnostics_LeavesCleanSuccessUntouched()
    {
        var diagnostics = FfprobeOutputPolicy.ComposeDiagnostics([], 0, "  ");

        Assert.Empty(diagnostics);
    }
}
