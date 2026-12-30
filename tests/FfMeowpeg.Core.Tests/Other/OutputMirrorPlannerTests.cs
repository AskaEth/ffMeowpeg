using FfMeowpeg.Core.Other;

namespace FfMeowpeg.Core.Tests.Other;

public sealed class OutputMirrorPlannerTests
{
    [Fact]
    public void Analyze_FlatImportIsStructurallyMirrorableButHasNoEffect()
    {
        var analysis = OutputMirrorPlanner.Analyze(
            [@"D:\Incoming\a.srt", @"D:\Incoming\b.srt"],
            @"D:\Out");

        Assert.Equal(@"D:\Incoming", analysis.Root);
        Assert.False(analysis.HasNestedSources);
        Assert.True(analysis.CanMirror);
        Assert.Equal(MirrorDisabledReason.SourcesAreFlat, analysis.Reason);
    }

    [Fact]
    public void Analyze_ChoosesTheNearestCommonAncestorForNestedImports()
    {
        var analysis = OutputMirrorPlanner.Analyze(
            [@"D:\Media\Set\Season 1\a.srt", @"D:\Media\Set\Season 2\b.srt"],
            @"D:\Out");

        Assert.Equal(@"D:\Media\Set", analysis.Root);
        Assert.True(analysis.HasNestedSources);
        Assert.True(analysis.CanMirror);
        Assert.Equal(MirrorDisabledReason.None, analysis.Reason);

        Assert.Equal(@"Season 1", OutputMirrorPlanner.GetRelativeSubdirectory(@"D:\Media\Set\Season 1\a.srt", @"D:\Media\Set"));
        Assert.Equal(@"Season 2", OutputMirrorPlanner.GetRelativeSubdirectory(@"D:\Media\Set\Season 2\b.srt", @"D:\Media\Set"));
        Assert.Equal(string.Empty, OutputMirrorPlanner.GetRelativeSubdirectory(@"D:\Media\Set\c.srt", @"D:\Media\Set"));
    }

    [Fact]
    public void Analyze_FallsBackWhenTheBatchSpansVolumes()
    {
        var analysis = OutputMirrorPlanner.Analyze(
            [@"C:\Media\a.srt", @"D:\Media\b.srt"],
            @"E:\Out");

        Assert.Null(analysis.Root);
        Assert.False(analysis.CanMirror);
        Assert.Equal(MirrorDisabledReason.NoCommonRoot, analysis.Reason);
    }

    [Fact]
    public void Analyze_FallsBackWhenTheCommonAncestorIsADriveRoot()
    {
        var analysis = OutputMirrorPlanner.Analyze(
            [@"C:\Work\a.srt", @"C:\Archive\b.srt"],
            @"D:\Out");

        Assert.Equal(@"C:\", analysis.Root);
        Assert.False(analysis.CanMirror);
        Assert.Equal(MirrorDisabledReason.RootIsFileSystemRoot, analysis.Reason);
    }

    [Fact]
    public void Analyze_RefusesAnOutputDirectoryInsideTheSourceTree()
    {
        var analysis = OutputMirrorPlanner.Analyze(
            [@"D:\Media\Set\S1\a.srt", @"D:\Media\Set\S2\b.srt"],
            @"D:\Media\Set\Out");

        Assert.True(analysis.OutputInsideSourceTree);
        Assert.False(analysis.CanMirror);
        Assert.Equal(MirrorDisabledReason.OutputInsideSourceTree, analysis.Reason);
    }

    [Fact]
    public void Analyze_RefusesAnOutputDirectoryEqualToASourceDirectory()
    {
        var analysis = OutputMirrorPlanner.Analyze(
            [@"D:\Media\Set\S1\a.srt"],
            @"D:\Media\Set\S1");

        Assert.False(analysis.CanMirror);
        Assert.Equal(MirrorDisabledReason.OutputInsideSourceTree, analysis.Reason);
    }

    [Fact]
    public void Analyze_EmptyBatchHasNoRoot()
    {
        var analysis = OutputMirrorPlanner.Analyze([], @"D:\Out");

        Assert.Null(analysis.Root);
        Assert.False(analysis.CanMirror);
        Assert.Equal(MirrorDisabledReason.NoSources, analysis.Reason);
    }

    [Fact]
    public void BuildOutputPath_AppendsTheRelativeSubdirectory()
    {
        Assert.Equal(
            @"D:\Out\Season 1\a.srt",
            OutputMirrorPlanner.BuildOutputPath(@"D:\Out", @"Season 1", "a.srt"));
        Assert.Equal(
            @"D:\Out\a.srt",
            OutputMirrorPlanner.BuildOutputPath(@"D:\Out", string.Empty, "a.srt"));
        Assert.Equal(
            @"D:\Out\a.srt",
            OutputMirrorPlanner.BuildOutputPath(@"D:\Out", null, "a.srt"));
    }

    [Fact]
    public void Analyze_FallsBackWhenTheFilesSitDirectlyUnderAUncShareRoot()
    {
        var analysis = OutputMirrorPlanner.Analyze(
            [@"\\server\share\dir1\a.srt", @"\\server\share\dir2\b.srt"],
            @"D:\Out");

        Assert.Equal(@"\\server\share\", analysis.Root);
        Assert.False(analysis.CanMirror);
        Assert.Equal(MirrorDisabledReason.RootIsFileSystemRoot, analysis.Reason);
    }

    [Fact]
    public void Analyze_FallsBackWhenTheFilesSpanUncShares()
    {
        var analysis = OutputMirrorPlanner.Analyze(
            [@"\\server\shareA\a.srt", @"\\server\shareB\b.srt"],
            @"D:\Out");

        Assert.Null(analysis.Root);
        Assert.False(analysis.CanMirror);
        Assert.Equal(MirrorDisabledReason.NoCommonRoot, analysis.Reason);
    }

    [Fact]
    public void Analyze_MirrorsDirectoriesBelowAUncShare()
    {
        var analysis = OutputMirrorPlanner.Analyze(
            [@"\\server\share\media\s1\a.srt", @"\\server\share\media\s2\b.srt"],
            @"D:\Out");

        Assert.Equal(@"\\server\share\media", analysis.Root);
        Assert.True(analysis.HasNestedSources);
        Assert.True(analysis.CanMirror);
        Assert.Equal(MirrorDisabledReason.None, analysis.Reason);
    }

    [Fact]
    public void BuildOutputPath_RejectsARelativeDirectoryThatEscapesTheOutputDirectory()
    {
        Assert.Throws<ArgumentException>(() => OutputMirrorPlanner.BuildOutputPath(
            @"D:\Out",
            @"..\..\evil",
            "a.srt"));
        Assert.Throws<ArgumentException>(() => OutputMirrorPlanner.BuildOutputPath(
            @"D:\Out",
            @"D:\Elsewhere",
            "a.srt"));
    }

    [Fact]
    public void BuildOutputPath_AllowsADottedPathThatStaysInside()
    {
        Assert.Equal(
            Path.GetFullPath(@"D:\Out\S2\a.srt"),
            OutputMirrorPlanner.BuildOutputPath(@"D:\Out", @"S1\..\S2", "a.srt"));
    }
}
