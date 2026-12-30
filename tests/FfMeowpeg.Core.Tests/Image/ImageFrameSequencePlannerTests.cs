using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Image;

namespace FfMeowpeg.Core.Tests.Image;

public sealed class ImageFrameSequencePlannerTests
{
    [Fact]
    public void Plan_KeepsThePatternInsideTheOutputDirectory()
    {
        var directory = CreateTempDirectory();
        try
        {
            var input = Path.Combine(directory, "clip.mp4");
            var output = Path.Combine(directory, "out");
            var layout = ImageSourceLayoutResolver.Analyze([input], output);

            var target = ImageFrameSequencePlanner.Plan(
                layout,
                output,
                input,
                "f_%05d.png",
                OutputConflictPolicy.Rename);

            Assert.Equal(Path.Combine(output, "f_%05d.png"), target.PatternPath);
            Assert.Equal(OutputPlanAction.Write, target.Action);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Plan_RejectsAPatternThatEscapesTheOutputDirectory()
    {
        var directory = CreateTempDirectory();
        try
        {
            var input = Path.Combine(directory, "clip.mp4");
            var output = Path.Combine(directory, "out");
            var layout = ImageSourceLayoutResolver.Analyze([input], output);
            var escaping = ".." + Path.DirectorySeparatorChar + ".." + Path.DirectorySeparatorChar + "f_%05d.png";

            Assert.Throws<InvalidOperationException>(
                () => ImageFrameSequencePlanner.Plan(layout, output, input, escaping, OutputConflictPolicy.Rename));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Plan_RejectsARootedPattern()
    {
        var directory = CreateTempDirectory();
        try
        {
            var input = Path.Combine(directory, "clip.mp4");
            var output = Path.Combine(directory, "out");
            var layout = ImageSourceLayoutResolver.Analyze([input], output);
            var rooted = Path.Combine(Path.GetPathRoot(directory) ?? Path.DirectorySeparatorChar.ToString(), "evil_%05d.png");

            Assert.Throws<InvalidOperationException>(
                () => ImageFrameSequencePlanner.Plan(layout, output, input, rooted, OutputConflictPolicy.Rename));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Plan_RequiresAPrintfPlaceholder()
    {
        var directory = CreateTempDirectory();
        try
        {
            var input = Path.Combine(directory, "clip.mp4");
            var layout = ImageSourceLayoutResolver.Analyze([input], Path.Combine(directory, "out"));

            Assert.Throws<ArgumentException>(
                () => ImageFrameSequencePlanner.Plan(
                    layout,
                    Path.Combine(directory, "out"),
                    input,
                    "f.png",
                    OutputConflictPolicy.Rename));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Plan_AppliesTheConflictPolicyToExistingFrames()
    {
        var directory = CreateTempDirectory();
        try
        {
            var input = Path.Combine(directory, "clip.mp4");
            var output = Path.Combine(directory, "out");
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "f_00001.png"), "existing");
            var layout = ImageSourceLayoutResolver.Analyze([input], output);

            var renamed = ImageFrameSequencePlanner.Plan(
                layout,
                output,
                input,
                "f_%05d.png",
                OutputConflictPolicy.Rename);
            Assert.Equal(Path.Combine(output, "f_%05d (2).png"), renamed.PatternPath);
            Assert.Equal(OutputPlanAction.Write, renamed.Action);

            var skipped = ImageFrameSequencePlanner.Plan(
                layout,
                output,
                input,
                "f_%05d.png",
                OutputConflictPolicy.Skip);
            Assert.Equal(OutputPlanAction.Skip, skipped.Action);

            Assert.Throws<IOException>(
                () => ImageFrameSequencePlanner.Plan(
                    layout,
                    output,
                    input,
                    "f_%05d.png",
                    OutputConflictPolicy.Fail));

            var overwritten = ImageFrameSequencePlanner.Plan(
                layout,
                output,
                input,
                "f_%05d.png",
                OutputConflictPolicy.Overwrite);
            Assert.Equal(OutputPlanAction.Overwrite, overwritten.Action);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ffmeowpeg-frames-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
