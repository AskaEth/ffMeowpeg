using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Output;

/// <summary>
/// Promotes a completed temporary file (for example <c>clip.part.mp4</c>) to its final name. Same-volume
/// moves are atomic; when the move fails because the target is on another volume, the file is copied to a
/// staging file on the destination volume, promoted with a same-volume move, and the temporary file removed.
/// </summary>
public static class OutputCommitter
{
    public static void Commit(IOutputFileSystem fileSystem, OutputPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Commit(fileSystem, plan.TemporaryPath, plan.OutputPath, plan.Action == OutputPlanAction.Overwrite);
    }

    public static void Commit(
        IOutputFileSystem fileSystem,
        string temporaryPath,
        string outputPath,
        bool overwrite)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentException.ThrowIfNullOrWhiteSpace(temporaryPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        if (!fileSystem.FileExists(temporaryPath))
        {
            throw new FileNotFoundException(
                $"Temporary output file was not found: {temporaryPath}",
                temporaryPath);
        }

        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            fileSystem.CreateDirectory(directory);
        }

        try
        {
            fileSystem.Move(temporaryPath, outputPath, overwrite);
            return;
        }
        catch (IOException) when (overwrite || !fileSystem.FileExists(outputPath))
        {
            // Not a "target exists" failure, so treat it as a cross-volume move.
        }

        // Copy to the destination volume first: a failed copy must never leave a
        // truncated file under the final name, where Skip would accept it as complete.
        // The staging file is only ever written by this copy, never handed to ffmpeg, so
        // it does not need a muxer-recognisable extension. Its name also stays distinct
        // from the completed temporary file so a leftover copy is never mistaken for one.
        var stagingPath = outputPath + ".part.tmp";
        try
        {
            fileSystem.Copy(temporaryPath, stagingPath, overwrite: true);
            fileSystem.Move(stagingPath, outputPath, overwrite);
        }
        catch
        {
            Discard(fileSystem, stagingPath);
            throw;
        }

        fileSystem.Delete(temporaryPath);
    }

    public static void Discard(IOutputFileSystem fileSystem, string temporaryPath)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentException.ThrowIfNullOrWhiteSpace(temporaryPath);

        if (fileSystem.FileExists(temporaryPath))
        {
            fileSystem.Delete(temporaryPath);
        }
    }
}
