using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Image;

public sealed record ImageSequenceOutputTarget(string OutputPath, OutputPlanAction Action);

/// <summary>
/// Pre-plans the single output of a frame-sequence → video job with the same <see cref="IOutputPlanner"/>
/// and conflict policy the queue will use. Planning here keeps the path deterministic (Rename picks the
/// same " (2)" name the queue resolves) so post-processing targets the committed file, not an old one.
/// </summary>
public static class ImageSequenceOutputPlanner
{
    public static ImageSequenceOutputTarget Plan(
        IOutputPlanner planner,
        string inputPattern,
        string outputDirectory,
        string outputName,
        string extension,
        OutputConflictPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(planner);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPattern);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputName);
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);

        if (Path.IsPathRooted(outputName)
            || outputName.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }) >= 0
            || outputName is "." or "..")
        {
            throw new ArgumentException($"输出文件名不能包含路径：{outputName}", nameof(outputName));
        }

        var plan = planner.Plan(new OutputPlanRequest(
            inputPattern,
            outputDirectory,
            outputName,
            extension,
            policy));

        return new ImageSequenceOutputTarget(plan.OutputPath, plan.Action);
    }
}
