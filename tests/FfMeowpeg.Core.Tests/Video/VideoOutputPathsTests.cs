using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Output;
using FfMeowpeg.Core.Tests.Output;
using FfMeowpeg.Core.Video;

namespace FfMeowpeg.Core.Tests.Video;

public sealed class VideoOutputPathsTests
{
    [Fact]
    public void TwoRequestsWithTheSameTemplate_GetDistinctOutputAndTemporaryPaths()
    {
        var fileSystem = new FakeOutputFileSystem();
        var planner = new OutputPlanner(fileSystem);

        var plans = VideoOutputPaths.PlanUnique(
            planner,
            [
                new OutputPlanRequest(@"D:\Cards\A\clip.mp4", @"D:\Out", "clip", ".mp4"),
                new OutputPlanRequest(@"D:\Cards\B\clip.mp4", @"D:\Out", "clip", ".mp4"),
            ]);

        Assert.Equal(@"D:\Out\clip.mp4", plans[0].OutputPath);
        Assert.Equal(@"D:\Out\clip (2).mp4", plans[1].OutputPath);
        Assert.Equal(@"D:\Out\clip.part.mp4", plans[0].TemporaryPath);
        Assert.Equal(@"D:\Out\clip (2).part.mp4", plans[1].TemporaryPath);
        Assert.NotEqual(plans[0].TemporaryPath, plans[1].TemporaryPath);
        Assert.NotEqual(plans[0].OutputPath, plans[1].OutputPath);
    }

    [Fact]
    public void ExistingFileOnDisk_StillProducesUniquePaths()
    {
        var fileSystem = new FakeOutputFileSystem();
        fileSystem.AddFile(@"D:\Out\clip.mp4");
        var planner = new OutputPlanner(fileSystem);

        var plans = VideoOutputPaths.PlanUnique(
            planner,
            [
                new OutputPlanRequest(@"D:\Cards\A\clip.mp4", @"D:\Out", "clip", ".mp4"),
                new OutputPlanRequest(@"D:\Cards\B\clip.mp4", @"D:\Out", "clip", ".mp4"),
            ]);

        Assert.Equal(@"D:\Out\clip (2).mp4", plans[0].OutputPath);
        Assert.Equal(@"D:\Out\clip (3).mp4", plans[1].OutputPath);
    }

    [Fact]
    public void DifferentDirectories_KeepTheMirroredSubdirectory()
    {
        var fileSystem = new FakeOutputFileSystem();
        var planner = new OutputPlanner(fileSystem);

        var plans = VideoOutputPaths.PlanUnique(
            planner,
            [
                new OutputPlanRequest(@"D:\Cards\A\clip.mp4", @"D:\Out\A", "clip", ".mp4"),
                new OutputPlanRequest(@"D:\Cards\B\clip.mp4", @"D:\Out\B", "clip", ".mp4"),
            ]);

        Assert.Equal(@"D:\Out\A\clip.mp4", plans[0].OutputPath);
        Assert.Equal(@"D:\Out\B\clip.mp4", plans[1].OutputPath);
    }

    [Fact]
    public void EmptyBatch_ReturnsNoPlans()
    {
        var planner = new OutputPlanner(new FakeOutputFileSystem());

        var plans = VideoOutputPaths.PlanUnique(planner, []);

        Assert.Empty(plans);
    }

    [Fact]
    public void ReservedPathFromARunningBatch_ForcesTheNextSuffix()
    {
        var planner = new OutputPlanner(new FakeOutputFileSystem());

        var plans = VideoOutputPaths.PlanUnique(
            planner,
            [new OutputPlanRequest(@"D:\Card2\C0001.MP4", @"D:\Out", "C0001", ".mp4")],
            reservedPaths: [@"D:\Out\C0001.mp4"]);

        Assert.Equal(@"D:\Out\C0001 (2).mp4", plans[0].OutputPath);
        Assert.Equal(@"D:\Out\C0001 (2).part.mp4", plans[0].TemporaryPath);
    }

    [Fact]
    public void ExistingPartFile_IsTreatedAsAConflict()
    {
        var planner = new OutputPlanner(new FakeOutputFileSystem());

        var plans = VideoOutputPaths.PlanUnique(
            planner,
            [new OutputPlanRequest(@"D:\Card2\C0001.MP4", @"D:\Out", "C0001", ".mp4")],
            temporaryExists: path =>
                path.Equals(@"D:\Out\C0001.part.mp4", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(@"D:\Out\C0001 (2).mp4", plans[0].OutputPath);
        Assert.Equal(@"D:\Out\C0001 (2).part.mp4", plans[0].TemporaryPath);
    }

    [Fact]
    public void ReservedPathAndInBatchDuplicates_StayUnique()
    {
        var planner = new OutputPlanner(new FakeOutputFileSystem());

        var plans = VideoOutputPaths.PlanUnique(
            planner,
            [
                new OutputPlanRequest(@"D:\Card2\clip.mp4", @"D:\Out", "clip", ".mp4"),
                new OutputPlanRequest(@"D:\Card3\clip.mp4", @"D:\Out", "clip", ".mp4"),
                new OutputPlanRequest(@"D:\Card4\clip.mp4", @"D:\Out", "clip", ".mp4"),
            ],
            reservedPaths: [@"D:\Out\clip.mp4"]);

        Assert.Equal(@"D:\Out\clip (2).mp4", plans[0].OutputPath);
        Assert.Equal(@"D:\Out\clip (3).mp4", plans[1].OutputPath);
        Assert.Equal(@"D:\Out\clip (4).mp4", plans[2].OutputPath);
    }

    [Fact]
    public void InvalidTemplate_IsReportedAsVideoConfigurationException()
    {
        var planner = new OutputPlanner(new FakeOutputFileSystem());

        var exception = Assert.Throws<VideoConfigurationException>(
            () => VideoOutputPaths.PlanUnique(
                planner,
                [new OutputPlanRequest(@"D:\a.mp4", @"D:\Out", "{FileName}", ".mp4")]));

        Assert.Contains("规划", exception.Message);
        Assert.IsType<FormatException>(exception.InnerException);
    }
}
