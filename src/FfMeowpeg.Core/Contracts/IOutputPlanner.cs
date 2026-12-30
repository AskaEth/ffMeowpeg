namespace FfMeowpeg.Core.Contracts;

public enum OutputConflictPolicy
{
    Fail,
    Overwrite,
    Rename,
    Skip
}

public enum OutputPlanAction
{
    Write,
    Overwrite,
    Skip
}

public sealed record OutputPlanRequest(
    string InputPath,
    string OutputDirectory,
    string FileNameTemplate,
    string OutputExtension,
    OutputConflictPolicy ConflictPolicy = OutputConflictPolicy.Rename);

public sealed record OutputPlan(
    string OutputPath,
    string TemporaryPath,
    OutputPlanAction Action);

public interface IOutputPlanner
{
    OutputPlan Plan(OutputPlanRequest request);
}
