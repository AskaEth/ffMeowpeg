using FfMeowpeg.Core.Audio;

namespace FfMeowpeg.Core.Tests.Audio;

public sealed class SourceTreeMirrorTests
{
    private static readonly string BaseDirectory =
        Path.Combine(Path.GetTempPath(), "ffmeowpeg-source-mirror");

    private static readonly string MediaDirectory = Path.Combine(BaseDirectory, "Media");

    private static readonly string OutputDirectory = Path.Combine(BaseDirectory, "Out");

    [Fact]
    public void Plan_SingleDirectory_EnablesFlatOutputUnderRoot()
    {
        var plan = SourceTreeMirror.Plan(
            OutputDirectory,
            [
                Path.Combine(MediaDirectory, "one.wav"),
                Path.Combine(MediaDirectory, "two.wav"),
            ]);

        Assert.True(plan.CanMirror);
        Assert.False(plan.HasNestedSources);
        Assert.Equal(MediaDirectory, plan.MirrorRoot);
        Assert.Equal(
            Path.Combine(OutputDirectory, "one.mp3"),
            plan.BuildOutputPath(Path.Combine(MediaDirectory, "one.wav"), "one", ".mp3"));
    }

    [Fact]
    public void Plan_NestedDirectories_MirrorsRelativeFolders()
    {
        var plan = SourceTreeMirror.Plan(
            OutputDirectory,
            [
                Path.Combine(MediaDirectory, "disc1", "one.wav"),
                Path.Combine(MediaDirectory, "disc2", "sub", "two.wav"),
            ]);

        Assert.True(plan.CanMirror);
        Assert.True(plan.HasNestedSources);
        Assert.Equal(MediaDirectory, plan.MirrorRoot);
        Assert.Equal(
            Path.Combine(OutputDirectory, "disc1", "one.mp3"),
            plan.BuildOutputPath(Path.Combine(MediaDirectory, "disc1", "one.wav"), "one", ".mp3"));
        Assert.Equal(
            Path.Combine(OutputDirectory, "disc2", "sub", "two.mp3"),
            plan.BuildOutputPath(Path.Combine(MediaDirectory, "disc2", "sub", "two.wav"), "two", ".mp3"));
    }

    [Fact]
    public void Plan_OutputInsideSourceTree_DisablesMirror()
    {
        var plan = SourceTreeMirror.Plan(
            Path.Combine(MediaDirectory, "out"),
            [
                Path.Combine(MediaDirectory, "disc1", "one.wav"),
                Path.Combine(MediaDirectory, "disc2", "two.wav"),
            ]);

        Assert.False(plan.CanMirror);
        Assert.Contains("输出目录", plan.DisabledReason!);
    }

    [Fact]
    public void Plan_OutputEqualsSourceDirectory_DisablesMirror()
    {
        var plan = SourceTreeMirror.Plan(
            Path.Combine(MediaDirectory, "disc1"),
            [Path.Combine(MediaDirectory, "disc1", "one.wav")]);

        Assert.False(plan.CanMirror);
    }

    [Fact]
    public void Flat_BuildOutputPath_IgnoresSourceTree()
    {
        var plan = SourceMirrorPlan.Flat(OutputDirectory);

        Assert.Equal(
            Path.Combine(OutputDirectory, "one.mp3"),
            plan.BuildOutputPath(Path.Combine(MediaDirectory, "disc1", "deep", "one.wav"), "one", ".mp3"));
    }

    [Fact]
    public void AnalyzeSources_SingleFile_ReportsItsDirectoryAsRoot()
    {
        var root = SourceTreeMirror.AnalyzeSources([Path.Combine(MediaDirectory, "one.wav")]);

        Assert.Equal(MediaDirectory, root.Root);
        Assert.False(root.HasNestedSources);
        Assert.Null(root.DisabledReason);
    }

    [Fact]
    public void AnalyzeSources_PrefersTheNearestCommonDirectory()
    {
        var root = SourceTreeMirror.AnalyzeSources(
        [
            Path.Combine(MediaDirectory, "disc1", "one.wav"),
            Path.Combine(MediaDirectory, "disc1", "backup", "two.wav"),
            Path.Combine(MediaDirectory, "disc1", "three.wav"),
        ]);

        Assert.Equal(Path.Combine(MediaDirectory, "disc1"), root.Root);
        Assert.True(root.HasNestedSources);
    }

    [Fact]
    public void AnalyzeSources_DriveRootCommonAncestor_DisablesMirror()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var root = SourceTreeMirror.AnalyzeSources([@"D:\one.wav", @"D:\Music\two.wav"]);

        Assert.Null(root.Root);
        Assert.Contains("磁盘或共享根目录", root.DisabledReason!);
    }

    [Fact]
    public void AnalyzeSources_CrossDrive_DisablesMirror()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var root = SourceTreeMirror.AnalyzeSources([@"D:\Media\one.wav", @"E:\Other\two.wav"]);

        Assert.Null(root.Root);
        Assert.Contains("跨磁盘", root.DisabledReason!);
    }

    [Fact]
    public void AnalyzeSources_UncShareRoot_DisablesMirror()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var root = SourceTreeMirror.AnalyzeSources(
            [@"\\server\share\Media\one.wav", @"\\server\share\Other\two.wav"]);

        Assert.Null(root.Root);
        Assert.Contains("根目录", root.DisabledReason!);
    }

    [Fact]
    public void AnalyzeSources_CrossUncShare_DisablesMirror()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var root = SourceTreeMirror.AnalyzeSources(
            [@"\\server\share1\Media\one.wav", @"\\server\share2\Other\two.wav"]);

        Assert.Null(root.Root);
        Assert.Contains("扁平输出", root.DisabledReason!);
    }

    [Fact]
    public void AnalyzeSources_WindowsIsCaseInsensitive()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var root = SourceTreeMirror.AnalyzeSources([@"D:\Media\one.wav", @"d:\media\sub\two.wav"]);

        Assert.NotNull(root.Root);
        Assert.Equal(@"D:\Media", root.Root!, ignoreCase: true);
        Assert.True(root.HasNestedSources);

        var plan = SourceTreeMirror.Plan(@"C:\Out", [@"D:\Media\one.wav", @"d:\media\sub\two.wav"]);
        Assert.True(plan.CanMirror);
        Assert.Equal(
            @"C:\Out\sub\two.mp3",
            plan.BuildOutputPath(@"d:\media\sub\two.wav", "two", ".mp3"));
    }

    [Fact]
    public void Plan_NormalizesTrailingAndDuplicateSeparators()
    {
        var outputWithSeparator = OutputDirectory + Path.DirectorySeparatorChar;
        var messyFile = MediaDirectory
            + Path.DirectorySeparatorChar
            + Path.DirectorySeparatorChar
            + "one.wav";
        var nestedFile = Path.Combine(MediaDirectory, "disc2", "two.wav");

        var plan = SourceTreeMirror.Plan(outputWithSeparator, [messyFile, nestedFile]);

        Assert.True(plan.CanMirror);
        Assert.Equal(MediaDirectory, plan.MirrorRoot);
        Assert.Equal(
            Path.Combine(OutputDirectory, "disc2", "two.mp3"),
            plan.BuildOutputPath(nestedFile, "two", ".mp3"));
    }

    [Fact]
    public void AnalyzeSources_NormalizesRelativePaths()
    {
        var relativeDirectory = Path.Combine("relative", "media");
        var relativeFile = Path.Combine(relativeDirectory, "one.wav");

        var root = SourceTreeMirror.AnalyzeSources([relativeFile]);

        Assert.Equal(Path.GetFullPath(relativeDirectory), root.Root);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../escape")]
    [InlineData("sub/name")]
    [InlineData(@"sub\name")]
    [InlineData(@"C:\absolute")]
    public void BuildOutputPath_RejectsNamesWithPaths(string fileName)
    {
        var plan = SourceMirrorPlan.Flat(OutputDirectory);

        Assert.Throws<ArgumentException>(() => plan.BuildOutputPath("in.wav", fileName, ".mp3"));
    }

    [Fact]
    public void BuildOutputPath_RejectsInvalidExtension()
    {
        var plan = SourceMirrorPlan.Flat(OutputDirectory);

        Assert.Throws<ArgumentException>(() => plan.BuildOutputPath("in.wav", "one", "mp3"));
        Assert.Throws<ArgumentException>(() => plan.BuildOutputPath("in.wav", "one", "/tmp/out"));
    }
}
