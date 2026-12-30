using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Output;

namespace FfMeowpeg.Core.Tests.Output;

public sealed class OutputPlannerTests
{
    private readonly FakeOutputFileSystem _fileSystem = new();

    [Fact]
    public void Plan_WritesWhenNoConflict()
    {
        var planner = new OutputPlanner(_fileSystem);

        var plan = planner.Plan(Request());

        Assert.Equal(Path.Combine("out", "clip_out.mp4"), plan.OutputPath);
        Assert.Equal(Path.Combine("out", "clip_out.part.mp4"), plan.TemporaryPath);
        Assert.Equal(OutputPlanAction.Write, plan.Action);
    }

    [Fact]
    public void Plan_FailThrowsWhenTargetExists()
    {
        var target = Path.Combine("out", "clip_out.mp4");
        _fileSystem.AddFile(target);
        var planner = new OutputPlanner(_fileSystem);

        var exception = Assert.Throws<IOException>(() => planner.Plan(Request(OutputConflictPolicy.Fail)));

        Assert.Contains(target, exception.Message);
    }

    [Fact]
    public void Plan_OverwriteTargetsExistingFile()
    {
        _fileSystem.AddFile(Path.Combine("out", "clip_out.mp4"));
        var planner = new OutputPlanner(_fileSystem);

        var plan = planner.Plan(Request(OutputConflictPolicy.Overwrite));

        Assert.Equal(Path.Combine("out", "clip_out.mp4"), plan.OutputPath);
        Assert.Equal(Path.Combine("out", "clip_out.part.mp4"), plan.TemporaryPath);
        Assert.Equal(OutputPlanAction.Overwrite, plan.Action);
    }

    [Fact]
    public void Plan_RenameFindsNextFreeName()
    {
        _fileSystem.AddFile(Path.Combine("out", "clip_out.mp4"));
        _fileSystem.AddFile(Path.Combine("out", "clip_out (2).mp4"));
        var planner = new OutputPlanner(_fileSystem);

        var plan = planner.Plan(Request(OutputConflictPolicy.Rename));

        Assert.Equal(Path.Combine("out", "clip_out (3).mp4"), plan.OutputPath);
        Assert.Equal(Path.Combine("out", "clip_out (3).part.mp4"), plan.TemporaryPath);
        Assert.Equal(OutputPlanAction.Write, plan.Action);
    }

    [Fact]
    public void Plan_SkipKeepsExistingFileUntouched()
    {
        var target = Path.Combine("out", "clip_out.mp4");
        _fileSystem.AddFile(target);
        var planner = new OutputPlanner(_fileSystem);

        var plan = planner.Plan(Request(OutputConflictPolicy.Skip));

        Assert.Equal(target, plan.OutputPath);
        Assert.Equal(OutputPlanAction.Skip, plan.Action);
        Assert.Empty(_fileSystem.Moves);
        Assert.Empty(_fileSystem.Copies);
    }

    [Fact]
    public void Plan_SkipRewritesZeroByteLeftover()
    {
        var target = Path.Combine("out", "clip_out.mp4");
        _fileSystem.AddFile(target, length: 0);
        var planner = new OutputPlanner(_fileSystem);

        var plan = planner.Plan(Request(OutputConflictPolicy.Skip));

        Assert.Equal(target, plan.OutputPath);
        Assert.Equal(OutputPlanAction.Write, plan.Action);
    }

    [Fact]
    public void Plan_SanitizesIllegalCharactersAndReservedNames()
    {
        var planner = new OutputPlanner(_fileSystem);

        var illegal = planner.Plan(new OutputPlanRequest(
            Path.Combine("media", "bad:na*me?.mkv"),
            "out",
            "{name}",
            ".mp4"));
        Assert.Equal(Path.Combine("out", "bad_na_me_.mp4"), illegal.OutputPath);

        var trailing = planner.Plan(new OutputPlanRequest(
            Path.Combine("media", "clip.mkv"),
            "out",
            "clip. ",
            "mp4"));
        Assert.Equal(Path.Combine("out", "clip.mp4"), trailing.OutputPath);

        var reserved = planner.Plan(new OutputPlanRequest(
            Path.Combine("media", "clip.mkv"),
            "out",
            "CON",
            "mp4"));
        Assert.Equal(Path.Combine("out", "_CON.mp4"), reserved.OutputPath);
    }

    [Fact]
    public void Plan_RendersTemplateVariablesAndEscapes()
    {
        var planner = new OutputPlanner(_fileSystem);

        var named = planner.Plan(new OutputPlanRequest(
            Path.Combine("media", "trip", "clip.mkv"),
            "out",
            "{parent}_{name}_from_{ext}",
            "mp4"));
        Assert.Equal(Path.Combine("out", "trip_clip_from_mkv.mp4"), named.OutputPath);

        var filename = planner.Plan(new OutputPlanRequest(
            Path.Combine("media", "clip.mkv"),
            "out",
            "{filename}",
            "mkv"));
        Assert.Equal(Path.Combine("out", "clip.mkv"), filename.OutputPath);

        var escaped = planner.Plan(new OutputPlanRequest(
            Path.Combine("media", "clip.mkv"),
            "out",
            "{{name}}",
            "mp4"));
        Assert.Equal(Path.Combine("out", "{name}.mp4"), escaped.OutputPath);
    }

    [Fact]
    public void Plan_RejectsUnknownTemplateVariablesAndInvalidExtensions()
    {
        var planner = new OutputPlanner(_fileSystem);

        Assert.Throws<FormatException>(() => planner.Plan(new OutputPlanRequest("clip.mp4", "out", "{bogus}", "mp4")));
        Assert.Throws<FormatException>(() => planner.Plan(new OutputPlanRequest("clip.mp4", "out", "{name", "mp4")));
        Assert.Throws<FormatException>(() => planner.Plan(new OutputPlanRequest("clip.mp4", "out", "name}", "mp4")));
        Assert.Throws<ArgumentException>(() => planner.Plan(new OutputPlanRequest("clip.mp4", "out", "{name}", "  ")));
        Assert.Throws<ArgumentException>(() => planner.Plan(new OutputPlanRequest("clip.mp4", "out", "{name}", "m p4")));
    }

    [Fact]
    public void Plan_MirrorsInputSubdirectoriesUnderMirrorRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "ffmeowpeg-mirror");
        var planner = new OutputPlanner(
            _fileSystem,
            new OutputPlannerOptions(MirrorSubdirectories: true, MirrorRoot: root));

        var nested = planner.Plan(new OutputPlanRequest(
            Path.Combine(root, "2024", "trip", "clip.mkv"),
            "out",
            "{name}",
            "mp4"));
        Assert.Equal(Path.Combine("out", "2024", "trip", "clip.mp4"), nested.OutputPath);

        var atRoot = planner.Plan(new OutputPlanRequest(
            Path.Combine(root, "clip.mkv"),
            "out",
            "{name}",
            "mp4"));
        Assert.Equal(Path.Combine("out", "clip.mp4"), atRoot.OutputPath);

        var outside = planner.Plan(new OutputPlanRequest(
            Path.Combine(Path.GetPathRoot(Path.GetFullPath(root))!, "elsewhere", "clip.mkv"),
            "out",
            "{name}",
            "mp4"));
        Assert.Equal(Path.Combine("out", "clip.mp4"), outside.OutputPath);
    }

    [Fact]
    public void Plan_FlattensInputThatDoesNotShareTheMirrorRoot()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), "ffmeowpeg-mirror");
        var planner = new OutputPlanner(
            _fileSystem,
            new OutputPlannerOptions(MirrorSubdirectories: true, MirrorRoot: root));

        // Path.GetRelativePath returns the absolute directory when roots differ
        // (another drive letter or UNC share); it must not replace the output directory.
        var currentDrive = Path.GetPathRoot(Path.GetFullPath(root))![0];
        var otherDrive = currentDrive is 'Z' or 'z' ? 'Y' : 'Z';
        var rootedInputs = new[]
        {
            otherDrive + @":\Media\clip.mkv",
            @"\\server\share\Media\clip.mkv",
        };

        foreach (var input in rootedInputs)
        {
            var plan = planner.Plan(new OutputPlanRequest(
                input,
                "out",
                "{name}",
                "mkv",
                OutputConflictPolicy.Overwrite));

            Assert.Equal(Path.Combine("out", "clip.mkv"), plan.OutputPath);
            Assert.Equal(Path.Combine("out", "clip.part.mkv"), plan.TemporaryPath);
            Assert.NotEqual(input, plan.TemporaryPath);
        }
    }

    [Fact]
    public void Plan_DoesNotMirrorWhenDisabled()
    {
        var planner = new OutputPlanner(_fileSystem);

        var plan = planner.Plan(new OutputPlanRequest(
            Path.Combine("media", "trip", "clip.mkv"),
            "out",
            "{name}",
            "mp4"));

        Assert.Equal(Path.Combine("out", "clip.mp4"), plan.OutputPath);
    }

    [Fact]
    public void Plan_NormalizesExtension()
    {
        var planner = new OutputPlanner(_fileSystem);

        var plan = planner.Plan(new OutputPlanRequest(Path.Combine("media", "clip.mkv"), "out", "{name}", ".MP4"));

        Assert.Equal(Path.Combine("out", "clip.mp4"), plan.OutputPath);
    }

    [Fact]
    public void Plan_UsesTheTemporaryPathHelperForEveryConflictPolicy()
    {
        var planner = new OutputPlanner(_fileSystem);

        foreach (var policy in Enum.GetValues<OutputConflictPolicy>())
        {
            var plan = planner.Plan(Request(policy));

            Assert.Equal(OutputPlanner.GetTemporaryPath(plan.OutputPath), plan.TemporaryPath);
            Assert.NotEqual(plan.OutputPath, plan.TemporaryPath);
            Assert.Equal(Path.GetDirectoryName(plan.OutputPath), Path.GetDirectoryName(plan.TemporaryPath));
        }
    }

    [Fact]
    public void Plan_RenameIgnoresALeftoverTemporaryFile()
    {
        // A stale clip_out.part.mp4 belongs to an interrupted encode; it must not push the
        // final name to "clip_out (2).mp4".
        _fileSystem.AddFile(Path.Combine("out", "clip_out.part.mp4"));
        var planner = new OutputPlanner(_fileSystem);

        var plan = planner.Plan(Request(OutputConflictPolicy.Rename));

        Assert.Equal(Path.Combine("out", "clip_out.mp4"), plan.OutputPath);
        Assert.Equal(Path.Combine("out", "clip_out.part.mp4"), plan.TemporaryPath);
        Assert.Equal(OutputPlanAction.Write, plan.Action);
    }

    [Fact]
    public void Plan_SkipStillWritesWhenOnlyTheTemporaryFileExists()
    {
        _fileSystem.AddFile(Path.Combine("out", "clip_out.part.mp4"));
        var planner = new OutputPlanner(_fileSystem);

        var plan = planner.Plan(Request(OutputConflictPolicy.Skip));

        Assert.Equal(Path.Combine("out", "clip_out.mp4"), plan.OutputPath);
        Assert.Equal(Path.Combine("out", "clip_out.part.mp4"), plan.TemporaryPath);
        Assert.Equal(OutputPlanAction.Write, plan.Action);
    }

    [Theory]
    [InlineData("clip.mp4", "clip.part.mp4")]
    [InlineData("clip.mkv", "clip.part.mkv")]
    [InlineData("clip", "clip.part")]
    [InlineData("a.tar.gz", "a.tar.part.gz")]
    [InlineData(".hidden", ".hidden.part")]
    [InlineData("clip.MP4", "clip.part.MP4")]
    public void GetTemporaryPath_KeepsTheContainerExtensionLast(string output, string expected)
    {
        Assert.Equal(expected, OutputPlanner.GetTemporaryPath(output));
    }

    [Fact]
    public void GetTemporaryPath_KeepsTheDirectory()
    {
        var output = Path.Combine("media", "out", "clip.mp4");

        var temporary = OutputPlanner.GetTemporaryPath(output);

        Assert.Equal(Path.Combine("media", "out", "clip.part.mp4"), temporary);
        Assert.Equal(Path.GetDirectoryName(output), Path.GetDirectoryName(temporary));
    }

    [Fact]
    public void GetTemporaryPath_RejectsPathsWithoutAFileName()
    {
        Assert.Throws<ArgumentException>(() => OutputPlanner.GetTemporaryPath(" "));
        Assert.Throws<ArgumentException>(() => OutputPlanner.GetTemporaryPath(string.Empty));

        var directoryOnly = Path.Combine("out", "media") + Path.DirectorySeparatorChar;
        Assert.Throws<ArgumentException>(() => OutputPlanner.GetTemporaryPath(directoryOnly));
    }

    private static OutputPlanRequest Request(OutputConflictPolicy policy = OutputConflictPolicy.Rename) =>
        new(Path.Combine("media", "clip.mkv"), "out", "{name}_out", "mp4", policy);
}
