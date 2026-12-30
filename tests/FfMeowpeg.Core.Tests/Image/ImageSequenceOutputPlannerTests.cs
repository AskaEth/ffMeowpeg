using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Image;
using FfMeowpeg.Core.Output;

namespace FfMeowpeg.Core.Tests.Image;

public sealed class ImageSequenceOutputPlannerTests
{
    [Fact]
    public void Plan_RenameMovesToANewNameWhenTheTargetExists()
    {
        var directory = CreateTempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "sequence.png"), "OLD");

            var target = ImageSequenceOutputPlanner.Plan(
                new OutputPlanner(),
                @"D:\frames\f_%05d.png",
                directory,
                "sequence",
                ".png",
                OutputConflictPolicy.Rename);

            Assert.Equal(Path.Combine(directory, "sequence (2).png"), target.OutputPath);
            Assert.Equal(OutputPlanAction.Write, target.Action);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Plan_AppliesSkipOverwriteAndFail()
    {
        var directory = CreateTempDirectory();
        try
        {
            var existing = Path.Combine(directory, "sequence.png");
            File.WriteAllText(existing, "OLD");

            var skipped = ImageSequenceOutputPlanner.Plan(
                new OutputPlanner(),
                @"D:\frames\f_%05d.png",
                directory,
                "sequence",
                ".png",
                OutputConflictPolicy.Skip);
            Assert.Equal(OutputPlanAction.Skip, skipped.Action);
            Assert.Equal(existing, skipped.OutputPath);

            var overwritten = ImageSequenceOutputPlanner.Plan(
                new OutputPlanner(),
                @"D:\frames\f_%05d.png",
                directory,
                "sequence",
                ".png",
                OutputConflictPolicy.Overwrite);
            Assert.Equal(OutputPlanAction.Overwrite, overwritten.Action);
            Assert.Equal(existing, overwritten.OutputPath);

            Assert.Throws<IOException>(
                () => ImageSequenceOutputPlanner.Plan(
                    new OutputPlanner(),
                    @"D:\frames\f_%05d.png",
                    directory,
                    "sequence",
                    ".png",
                    OutputConflictPolicy.Fail));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Plan_RejectsNamesWithPathSegments()
    {
        var directory = CreateTempDirectory();
        try
        {
            Assert.Throws<ArgumentException>(
                () => ImageSequenceOutputPlanner.Plan(
                    new OutputPlanner(),
                    @"D:\frames\f_%05d.png",
                    directory,
                    "../escape",
                    ".png",
                    OutputConflictPolicy.Rename));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ffmeowpeg-seq-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
