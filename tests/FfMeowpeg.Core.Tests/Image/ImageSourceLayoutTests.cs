using FfMeowpeg.Core.Image;

namespace FfMeowpeg.Core.Tests.Image;

public sealed class ImageSourceLayoutTests
{
    [Fact]
    public void FlatImport_HasNoNestedSources()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var layout = ImageSourceLayoutResolver.Analyze([@"D:\src\a.png", @"D:\src\b.png"]);

        Assert.False(layout.HasNestedSources);
        Assert.True(layout.CanMirror);
        Assert.Equal(ImageMirrorDisabledReason.SourcesAreFlat, layout.DisabledReason);
        Assert.Equal(@"D:\src", layout.MirrorRoot);
    }

    [Fact]
    public void SingleLevel_UsesTheSharedFolderAsTheRoot()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var layout = ImageSourceLayoutResolver.Analyze([@"D:\src\a.png", @"D:\src\sub\b.png"]);

        Assert.True(layout.CanMirror);
        Assert.True(layout.HasNestedSources);
        Assert.Equal(ImageMirrorDisabledReason.None, layout.DisabledReason);
        Assert.Equal(@"D:\src", layout.MirrorRoot);
        Assert.Equal(string.Empty, layout.Entries.Single(entry => entry.InputPath.EndsWith("a.png", StringComparison.Ordinal)).RelativeDirectory);
        Assert.Equal("sub", layout.Entries.Single(entry => entry.InputPath.EndsWith("b.png", StringComparison.Ordinal)).RelativeDirectory);
    }

    [Fact]
    public void MultipleLevels_UseTheNearestCommonAncestor()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var layout = ImageSourceLayoutResolver.Analyze([@"D:\src\2024\jan\a.png", @"D:\src\2024\feb\b.png"]);

        Assert.True(layout.CanMirror);
        Assert.Equal(@"D:\src\2024", layout.MirrorRoot);
        Assert.Contains(layout.Entries, entry => entry.RelativeDirectory == "jan");
        Assert.Contains(layout.Entries, entry => entry.RelativeDirectory == "feb");
    }

    [Fact]
    public void DifferentDrives_FallBackToFlatOutput()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var layout = ImageSourceLayoutResolver.Analyze([@"D:\src\a.png", @"E:\media\b.png"]);

        Assert.False(layout.CanMirror);
        Assert.Null(layout.MirrorRoot);
        Assert.Equal(ImageMirrorDisabledReason.NoCommonRoot, layout.DisabledReason);
        Assert.Contains("盘符", layout.DisabledReasonText, StringComparison.Ordinal);
    }

    [Fact]
    public void DriveRootAsCommonAncestor_FallsBackToFlatOutput()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var layout = ImageSourceLayoutResolver.Analyze([@"D:\a.png", @"D:\media\b.png"]);

        Assert.False(layout.CanMirror);
        Assert.Null(layout.MirrorRoot);
        Assert.Equal(ImageMirrorDisabledReason.RootIsFileSystemRoot, layout.DisabledReason);
        Assert.Contains("盘符根", layout.DisabledReasonText, StringComparison.Ordinal);
    }

    [Fact]
    public void OutputInsideTheSourceTree_DisablesTheStructure()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var layout = ImageSourceLayoutResolver.Analyze(
            [@"D:\src\a.png", @"D:\src\sub\b.png"],
            @"D:\src\out");

        Assert.False(layout.CanMirror);
        Assert.True(layout.OutputInsideSourceTree);
        Assert.Equal(ImageMirrorDisabledReason.OutputInsideSourceTree, layout.DisabledReason);
        Assert.Contains("输出目录", layout.DisabledReasonText, StringComparison.Ordinal);
    }

    [Fact]
    public void OutputInsideASourceDirectory_DisablesTheStructure()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var layout = ImageSourceLayoutResolver.Analyze(
            [@"D:\src\a.png", @"D:\src\sub\b.png"],
            @"D:\src\sub");

        Assert.False(layout.CanMirror);
        Assert.Equal(ImageMirrorDisabledReason.OutputInsideSourceTree, layout.DisabledReason);
    }

    [Fact]
    public void OutputOutsideTheSourceTree_KeepsTheStructure()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var layout = ImageSourceLayoutResolver.Analyze(
            [@"D:\src\a.png", @"D:\src\sub\b.png"],
            @"D:\out");

        Assert.True(layout.CanMirror);
        Assert.False(layout.OutputInsideSourceTree);
    }

    [Fact]
    public void TryAnalyze_InvalidOutputDirectoryReturnsAFlatFallback()
    {
        var paths = new[] { @"D:\src\a.png", @"D:\src\sub\b.png" };

        var ok = ImageSourceLayoutResolver.TryAnalyze(
            paths,
            "C:\\bad\0dir",
            out var layout,
            out var error);

        Assert.False(ok);
        Assert.NotNull(error);
        Assert.False(layout.CanMirror);
        Assert.Equal(ImageMirrorDisabledReason.InvalidOutputDirectory, layout.DisabledReason);
        Assert.Equal(2, layout.Entries.Count);
        Assert.Contains("输出目录无效", layout.DisabledReasonText, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildOutputPath_MirrorsTheRelativeFolder()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var layout = ImageSourceLayoutResolver.Analyze([@"D:\src\a.png", @"D:\src\sub\b.png"]);

        Assert.Equal(@"D:\out\sub\b.jpg", layout.BuildOutputPath(@"D:\out", @"D:\src\sub\b.png", "b.jpg"));
        Assert.Equal(@"D:\out\a.jpg", layout.BuildOutputPath(@"D:\out", @"D:\src\a.png", "a.jpg"));
    }

    [Fact]
    public void BuildOutputPath_RefusesToEscapeTheOutputDirectory()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var layout = ImageSourceLayoutResolver.Analyze([@"D:\src\a.png", @"D:\src\sub\b.png"]);

        Assert.Throws<InvalidOperationException>(
            () => layout.BuildOutputPath(@"D:\out", @"D:\src\a.png", @"..\..\escape.jpg"));
    }
}
