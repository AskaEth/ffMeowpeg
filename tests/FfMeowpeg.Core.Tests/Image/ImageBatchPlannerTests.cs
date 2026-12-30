using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Image;
using FfMeowpeg.Core.Output;

namespace FfMeowpeg.Core.Tests.Image;

public sealed class ImageBatchPlannerTests
{
    private readonly ImageBatchPlanner planner = new();

    [Fact]
    public void Plan_RejectsAnInPlaceOverwriteOfTheSameInput()
    {
        var directory = CreateBatchDirectory();
        try
        {
            var input = Path.Combine(directory, "a.png");
            File.WriteAllText(input, "source");

            var exception = Assert.Throws<IOException>(
                () => planner.Plan(new ImageBatchRequest(
                    [input],
                    directory,
                    "{name}",
                    ".png",
                    OutputConflictPolicy.Overwrite)));

            Assert.Contains("输出路径与输入相同", exception.Message, StringComparison.Ordinal);
            Assert.Equal("source", File.ReadAllText(input));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Plan_NeverWritesOverAnotherBatchSource()
    {
        var directory = CreateBatchDirectory();
        try
        {
            var first = Path.Combine(directory, "a.png");
            var second = Path.Combine(directory, "b.jpg");
            File.WriteAllText(first, "a");
            File.WriteAllText(second, "b");

            var stub = new FixedOutputPlanner(request => request.InputPath.EndsWith("a.png", StringComparison.Ordinal)
                ? Path.Combine(directory, "b.jpg")
                : Path.Combine(directory, "c.jpg"));
            var batch = new ImageBatchPlanner(stub).Plan(new ImageBatchRequest(
                [first, second],
                directory,
                "{name}",
                ".jpg",
                OutputConflictPolicy.Overwrite));

            Assert.Equal(Path.Combine(directory, "b (2).jpg"), batch.Items[0].OutputPath);
            Assert.Equal(Path.Combine(directory, "c.jpg"), batch.Items[1].OutputPath);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Plan_OverwriteWithDuplicateNamesAndExistingTargetKeepsPathsDistinct()
    {
        var root = CreateBatchDirectory();
        try
        {
            var first = CreateInput(root, "2024", "a.png");
            var second = CreateInput(root, "2025", "a.png");
            var output = Path.Combine(root, "out");
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "a.png"), "existing");

            var batch = planner.Plan(new ImageBatchRequest(
                [first, second],
                output,
                "{name}",
                ".png",
                OutputConflictPolicy.Overwrite,
                PreserveStructure: false));

            Assert.Equal(Path.Combine(output, "a.png"), batch.Items[0].OutputPath);
            Assert.Equal(Path.Combine(output, "a (2).png"), batch.Items[1].OutputPath);
            Assert.Equal(OutputPlanAction.Overwrite, batch.Items[0].Action);
            Assert.Equal(OutputPlanAction.Write, batch.Items[1].Action);
            Assert.NotEqual(
                batch.Items[0].OutputPath + ".part",
                batch.Items[1].OutputPath + ".part");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Plan_SkipStillConvertsTheSecondDuplicateName()
    {
        var root = CreateBatchDirectory();
        try
        {
            var first = CreateInput(root, "2024", "a.png");
            var second = CreateInput(root, "2025", "a.png");
            var output = Path.Combine(root, "out");
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "a.png"), "existing");

            var batch = planner.Plan(new ImageBatchRequest(
                [first, second],
                output,
                "{name}",
                ".png",
                OutputConflictPolicy.Skip,
                PreserveStructure: false));

            Assert.Equal(Path.Combine(output, "a.png"), batch.Items[0].OutputPath);
            Assert.Equal(OutputPlanAction.Skip, batch.Items[0].Action);
            Assert.Equal(Path.Combine(output, "a (2).png"), batch.Items[1].OutputPath);
            Assert.Equal(OutputPlanAction.Write, batch.Items[1].Action);
            Assert.Single(batch.WritableItems);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateInput(string root, string folder, string fileName)
    {
        var directory = Path.Combine(root, "src", folder);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        File.WriteAllText(path, "source");
        return path;
    }

    private static string CreateBatchDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ffmeowpeg-batchsrc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class FixedOutputPlanner : IOutputPlanner
    {
        private readonly Func<OutputPlanRequest, string> resolve;

        public FixedOutputPlanner(Func<OutputPlanRequest, string> resolve)
        {
            this.resolve = resolve;
        }

        public OutputPlan Plan(OutputPlanRequest request)
        {
            var path = resolve(request);
            return new OutputPlan(path, path + ".part", OutputPlanAction.Write);
        }
    }

    [Fact]
    public void Plan_MirrorsAOneLevelSubfolder()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var plan = planner.Plan(new ImageBatchRequest(
            [@"D:\src\a.png", @"D:\src\sub\b.png"],
            @"D:\out",
            "{name}",
            ".jpg"));

        Assert.True(plan.StructurePreserved);
        Assert.Equal(@"D:\out\a.jpg", plan.Items[0].OutputPath);
        Assert.Equal(@"D:\out\sub\b.jpg", plan.Items[1].OutputPath);
        Assert.Equal("sub", plan.Items[1].RelativeDirectory);
    }

    [Fact]
    public void Plan_MirrorsMultipleLevelsBelowTheCommonRoot()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var plan = planner.Plan(new ImageBatchRequest(
            [@"D:\src\2024\jan\a.png", @"D:\src\2024\feb\b.png"],
            @"D:\out",
            "{name}",
            ".png"));

        Assert.True(plan.StructurePreserved);
        Assert.Equal(@"D:\out\jan\a.png", plan.Items[0].OutputPath);
        Assert.Equal(@"D:\out\feb\b.png", plan.Items[1].OutputPath);
        Assert.Equal(@"D:\src\2024", plan.Layout.MirrorRoot);
    }

    [Fact]
    public void Plan_FallsBackToFlatOutputAcrossDrives()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var plan = planner.Plan(new ImageBatchRequest(
            [@"D:\src\a.png", @"E:\media\b.png"],
            @"D:\out",
            "{name}",
            ".png"));

        Assert.False(plan.StructurePreserved);
        Assert.Equal(@"D:\out\a.png", plan.Items[0].OutputPath);
        Assert.Equal(@"D:\out\b.png", plan.Items[1].OutputPath);
        Assert.Equal(ImageMirrorDisabledReason.NoCommonRoot, plan.Layout.DisabledReason);
    }

    [Fact]
    public void Plan_CanBeAskedToDropTheStructure()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var plan = planner.Plan(new ImageBatchRequest(
            [@"D:\src\a.png", @"D:\src\sub\b.png"],
            @"D:\out",
            "{name}",
            ".png",
            PreserveStructure: false));

        Assert.False(plan.StructurePreserved);
        Assert.Equal(@"D:\out\b.png", plan.Items[1].OutputPath);
    }

    [Fact]
    public void Plan_AppliesTheNameTemplateAndDeduplicatesWithinTheBatch()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var plan = planner.Plan(new ImageBatchRequest(
            [@"D:\src\one\photo.png", @"D:\src\two\photo.png"],
            @"D:\out",
            "{parent}_{name}",
            ".jpg",
            PreserveStructure: false));

        Assert.Equal(@"D:\out\one_photo.jpg", plan.Items[0].OutputPath);
        Assert.Equal(@"D:\out\two_photo.jpg", plan.Items[1].OutputPath);

        var colliding = planner.Plan(new ImageBatchRequest(
            [@"D:\src\one\photo.png", @"D:\src\two\photo.png"],
            @"D:\out",
            "{name}",
            ".jpg",
            PreserveStructure: false));

        Assert.Equal(@"D:\out\photo.jpg", colliding.Items[0].OutputPath);
        Assert.Equal(@"D:\out\photo (2).jpg", colliding.Items[1].OutputPath);
    }

    [Fact]
    public void Plan_DelegatesConflictPolicyToTheOutputPlanner()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ffmeowpeg-batch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var existing = Path.Combine(directory, "photo.jpg");
            File.WriteAllText(existing, "existing");

            var renamed = planner.Plan(new ImageBatchRequest(
                [@"C:\media\photo.png"],
                directory,
                "{name}",
                ".jpg",
                OutputConflictPolicy.Rename));

            Assert.Equal(Path.Combine(directory, "photo (2).jpg"), renamed.Items[0].OutputPath);

            var skipped = planner.Plan(new ImageBatchRequest(
                [@"C:\media\photo.png"],
                directory,
                "{name}",
                ".jpg",
                OutputConflictPolicy.Skip));

            Assert.Equal(OutputPlanAction.Skip, skipped.Items[0].Action);
            Assert.Empty(skipped.WritableItems);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
