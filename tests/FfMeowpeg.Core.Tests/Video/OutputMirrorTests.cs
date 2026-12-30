using FfMeowpeg.Core.Video;

namespace FfMeowpeg.Core.Tests.Video;

public sealed class OutputMirrorTests
{
    private static readonly string[] NestedBatch =
    [
        @"D:\Videos\A\a.mp4",
        @"D:\Videos\B\deep\b.mp4",
    ];

    [Fact]
    public void SingleDirectory_IsFlatAndDisabled()
    {
        var plan = OutputMirror.Analyze([@"D:\Videos\a.mp4", @"D:\Videos\b.mp4"], @"D:\Out");

        Assert.Equal(@"D:\Videos", plan.MirrorRoot);
        Assert.False(plan.CanMirror);
        Assert.False(plan.HasNestedSources);
        Assert.Equal(MirrorDisabledReason.SourcesAreFlat, plan.Reason);
        Assert.Equal(@"D:\Out", OutputMirror.BuildOutputDirectory(@"D:\Videos\a.mp4", @"D:\Out", plan));
        Assert.Equal("a.mp4", OutputMirror.GetRelativePath(@"D:\Videos\a.mp4", plan));
    }

    [Fact]
    public void NestedBatch_PreservesSubfoldersUnderOutput()
    {
        var plan = OutputMirror.Analyze(NestedBatch, @"D:\Out");

        Assert.Equal(@"D:\Videos", plan.MirrorRoot);
        Assert.True(plan.CanMirror);
        Assert.True(plan.HasNestedSources);
        Assert.Equal(@"D:\Out\A", OutputMirror.BuildOutputDirectory(NestedBatch[0], @"D:\Out", plan));
        Assert.Equal(@"D:\Out\B\deep", OutputMirror.BuildOutputDirectory(NestedBatch[1], @"D:\Out", plan));
        Assert.Equal(@"B\deep\b.mp4", OutputMirror.GetRelativePath(NestedBatch[1], plan));
        Assert.Equal("B\\deep", OutputMirror.GetRelativeSubdirectory(NestedBatch[1], plan));
        Assert.Equal(
            @"D:\Out\A\clip.mp4",
            OutputMirror.BuildOutputPath(NestedBatch[0], @"D:\Out", "clip.mp4", plan));
    }

    [Fact]
    public void CrossVolume_HasNoCommonRootAndFallsBackToFlat()
    {
        var plan = OutputMirror.Analyze([@"D:\Videos\a.mp4", @"E:\Clips\b.mp4"], @"D:\Out");

        Assert.Null(plan.MirrorRoot);
        Assert.False(plan.CanMirror);
        Assert.Equal(MirrorDisabledReason.NoCommonRoot, plan.Reason);
        Assert.NotNull(plan.Message);
        Assert.Equal(@"D:\Out", OutputMirror.BuildOutputDirectory(@"D:\Videos\a.mp4", @"D:\Out", plan));
    }

    [Fact]
    public void VolumeRoot_DisablesMirror()
    {
        var plan = OutputMirror.Analyze([@"D:\a.mp4", @"D:\Videos\b.mp4"], @"D:\Out");

        Assert.False(plan.CanMirror);
        Assert.Equal(MirrorDisabledReason.RootIsFileSystemRoot, plan.Reason);
    }

    [Fact]
    public void OutputInsideMirrorRoot_DisablesMirrorToProtectSources()
    {
        var plan = OutputMirror.Analyze(NestedBatch, @"D:\Videos\converted");

        Assert.Equal(@"D:\Videos", plan.MirrorRoot);
        Assert.False(plan.CanMirror);
        Assert.True(plan.OutputInsideSourceTree);
        Assert.Equal(MirrorDisabledReason.OutputInsideSourceTree, plan.Reason);
        Assert.Contains("素材目录", plan.Message);
    }

    [Fact]
    public void OutputEqualToSourceSubdirectory_IsAlsoRejected()
    {
        var plan = OutputMirror.Analyze(NestedBatch, @"D:\Videos\A");

        Assert.False(plan.CanMirror);
        Assert.Equal(MirrorDisabledReason.OutputInsideSourceTree, plan.Reason);
    }

    [Fact]
    public void PreserveStructureOff_KeepsRootForDisplayButWritesFlat()
    {
        var plan = OutputMirror.Analyze(NestedBatch, @"D:\Out", preserveStructure: false);

        Assert.Equal(@"D:\Videos", plan.MirrorRoot);
        Assert.False(plan.CanMirror);
        Assert.Equal(MirrorDisabledReason.DisabledByUser, plan.Reason);
        Assert.Equal(@"D:\Out", OutputMirror.BuildOutputDirectory(NestedBatch[0], @"D:\Out", plan));
        Assert.Equal(@"A\a.mp4", OutputMirror.GetRelativePath(NestedBatch[0], plan));
    }

    [Fact]
    public void UncShareRoot_DisablesMirrorButNestedShareFolderWorks()
    {
        var shareRoot = OutputMirror.Analyze(
            [@"\\server\share\a.mp4", @"\\server\share\videos\b.mp4"],
            @"D:\Out");
        Assert.False(shareRoot.CanMirror);
        Assert.Equal(MirrorDisabledReason.RootIsFileSystemRoot, shareRoot.Reason);

        var shareFolder = OutputMirror.Analyze(
            [@"\\server\share\videos\a\a.mp4", @"\\server\share\videos\b\b.mp4"],
            @"D:\Out");
        Assert.Equal(@"\\server\share\videos", shareFolder.MirrorRoot);
        Assert.True(shareFolder.CanMirror);
        Assert.Equal(
            @"D:\Out\b",
            OutputMirror.BuildOutputDirectory(@"\\server\share\videos\b\b.mp4", @"D:\Out", shareFolder));
    }

    [Fact]
    public void SourceOutsideMirrorRoot_CannotEscapeTheOutputDirectory()
    {
        var plan = OutputMirror.Analyze(NestedBatch, @"D:\Out");

        Assert.Equal(string.Empty, OutputMirror.GetRelativeSubdirectory(@"D:\Elsewhere\c.mp4", plan));
        Assert.Equal(@"D:\Out", OutputMirror.BuildOutputDirectory(@"D:\Elsewhere\c.mp4", @"D:\Out", plan));
        Assert.Equal(
            @"D:\Out\c.mp4",
            OutputMirror.BuildOutputPath(@"D:\Elsewhere\c.mp4", @"D:\Out", "c.mp4", plan));
    }

    [Fact]
    public void EmptyBatch_ReportsNoFiles()
    {
        var plan = OutputMirror.Analyze([], @"D:\Out");

        Assert.Null(plan.MirrorRoot);
        Assert.Equal(MirrorDisabledReason.NoFiles, plan.Reason);
        Assert.False(plan.CanMirror);
    }
}
