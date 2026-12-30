using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Output;

namespace FfMeowpeg.Core.Tests.Output;

public sealed class OutputCommitterTests
{
    private readonly FakeOutputFileSystem _fileSystem = new();

    [Fact]
    public void Commit_MovesTemporaryFileWithinVolume()
    {
        var temporary = Path.Combine("out", "clip.part.mp4");
        var output = Path.Combine("out", "clip.mp4");
        _fileSystem.AddFile(temporary);

        OutputCommitter.Commit(_fileSystem, temporary, output, overwrite: false);

        Assert.Equal(new[] { (temporary, output) }, _fileSystem.Moves);
        Assert.Empty(_fileSystem.Copies);
        Assert.True(_fileSystem.FileExists(output));
        Assert.False(_fileSystem.FileExists(temporary));
        Assert.Equal(new[] { "out" }, _fileSystem.CreatedDirectories);
    }

    [Fact]
    public void Commit_FallsBackToCopyWhenMoveCrossesVolumes()
    {
        var temporary = Path.Combine("out", "clip.part.mp4");
        var output = Path.Combine("out", "clip.mp4");
        var staging = output + ".part.tmp";
        _fileSystem.AddFile(temporary);
        _fileSystem.SimulateCrossVolume = true;

        OutputCommitter.Commit(_fileSystem, temporary, output, overwrite: false);

        Assert.Equal(new[] { (staging, output) }, _fileSystem.Moves);
        Assert.Equal(new[] { (temporary, staging) }, _fileSystem.Copies);
        Assert.Equal(new[] { temporary }, _fileSystem.Deletes);
        Assert.True(_fileSystem.FileExists(output));
        Assert.False(_fileSystem.FileExists(temporary));
        Assert.False(_fileSystem.FileExists(staging));
    }

    [Fact]
    public void Commit_LeavesNoPartialOutputWhenCrossVolumeCopyFails()
    {
        var temporary = Path.Combine("out", "clip.part.mp4");
        var output = Path.Combine("out", "clip.mp4");
        var staging = output + ".part.tmp";
        _fileSystem.AddFile(temporary);
        _fileSystem.SimulateCrossVolume = true;
        _fileSystem.SimulateCopyFailure = true;

        Assert.Throws<IOException>(() => OutputCommitter.Commit(_fileSystem, temporary, output, overwrite: false));

        Assert.False(_fileSystem.FileExists(output));
        Assert.False(_fileSystem.FileExists(staging));
        Assert.True(_fileSystem.FileExists(temporary));
    }

    [Fact]
    public void Commit_RemovesStagingFileWhenPromotingFails()
    {
        var temporary = Path.Combine("out", "clip.part.mp4");
        var output = Path.Combine("out", "clip.mp4");
        var staging = output + ".part.tmp";
        _fileSystem.AddFile(temporary);
        _fileSystem.SimulateCrossVolume = true;
        _fileSystem.SimulateStagingMoveFailure = true;

        Assert.Throws<IOException>(() => OutputCommitter.Commit(_fileSystem, temporary, output, overwrite: false));

        Assert.False(_fileSystem.FileExists(staging));
        Assert.False(_fileSystem.FileExists(output));
        Assert.True(_fileSystem.FileExists(temporary));
        Assert.Equal(new[] { staging }, _fileSystem.Deletes);
    }

    [Fact]
    public void Commit_RejectsExistingDestinationWhenOverwriteIsDisabled()
    {
        var temporary = Path.Combine("out", "clip.part.mp4");
        var output = Path.Combine("out", "clip.mp4");
        _fileSystem.AddFile(temporary);
        _fileSystem.AddFile(output);

        Assert.Throws<IOException>(() => OutputCommitter.Commit(_fileSystem, temporary, output, overwrite: false));
        Assert.Empty(_fileSystem.Moves);
        Assert.Empty(_fileSystem.Copies);
    }

    [Fact]
    public void Commit_ReplacesExistingDestinationWhenOverwriteIsEnabled()
    {
        var temporary = Path.Combine("out", "clip.part.mp4");
        var output = Path.Combine("out", "clip.mp4");
        _fileSystem.AddFile(temporary);
        _fileSystem.AddFile(output);

        OutputCommitter.Commit(_fileSystem, temporary, output, overwrite: true);

        Assert.Equal(new[] { (temporary, output) }, _fileSystem.Moves);
        Assert.True(_fileSystem.FileExists(output));
        Assert.False(_fileSystem.FileExists(temporary));
    }

    [Fact]
    public void Commit_ThrowsWhenTemporaryFileIsMissing()
    {
        Assert.Throws<FileNotFoundException>(() =>
            OutputCommitter.Commit(_fileSystem, Path.Combine("out", "clip.part.mp4"), Path.Combine("out", "clip.mp4"), overwrite: false));
    }

    [Fact]
    public void Commit_UsesPlanOverwriteFlag()
    {
        var temporary = Path.Combine("out", "clip.part.mp4");
        var output = Path.Combine("out", "clip.mp4");
        _fileSystem.AddFile(temporary);
        _fileSystem.AddFile(output);

        OutputCommitter.Commit(_fileSystem, new OutputPlan(output, temporary, OutputPlanAction.Overwrite));

        Assert.Equal(new[] { (temporary, output) }, _fileSystem.Moves);
    }

    [Fact]
    public void Commit_PromotesThePlannerTemporaryPath()
    {
        var output = Path.Combine("out", "clip.mp4");
        var temporary = OutputPlanner.GetTemporaryPath(output);
        _fileSystem.AddFile(temporary);

        OutputCommitter.Commit(_fileSystem, new OutputPlan(output, temporary, OutputPlanAction.Write));

        Assert.Equal(Path.Combine("out", "clip.part.mp4"), temporary);
        Assert.Equal(new[] { (temporary, output) }, _fileSystem.Moves);
        Assert.True(_fileSystem.FileExists(output));
        Assert.False(_fileSystem.FileExists(temporary));
    }

    [Fact]
    public void Discard_DeletesTemporaryFileWhenPresent()
    {
        var temporary = Path.Combine("out", "clip.part.mp4");
        _fileSystem.AddFile(temporary);

        OutputCommitter.Discard(_fileSystem, temporary);
        OutputCommitter.Discard(_fileSystem, Path.Combine("out", "other.part"));

        Assert.Equal(new[] { temporary }, _fileSystem.Deletes);
        Assert.False(_fileSystem.FileExists(temporary));
    }
}
