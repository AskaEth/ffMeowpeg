using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Video;

/// <summary>
/// Builds unique output paths for one batch.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="IOutputPlanner"/> only checks files that already exist, so two inputs with the same base name
/// and template resolve to the same path and therefore the same <c>.part</c> temporary file. With more than
/// one queue slot those jobs would write the same file at the same time. This helper plans each request in
/// order and appends a numeric suffix to the template until the path is unused within the batch and not
/// already reserved by a job from an earlier batch.
/// </para>
/// <para>
/// A leftover <c>&lt;output&gt;.part</c> is treated as a conflict as well, because another encoder may still
/// be writing it. Planner failures (for example a <c>FormatException</c> from an invalid file-name template)
/// are translated into <see cref="VideoConfigurationException"/> so callers can show one diagnostic.
/// </para>
/// </remarks>
public static class VideoOutputPaths
{
    private const int MaximumAttempts = 1000;

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    public static IReadOnlyList<OutputPlan> PlanUnique(
        IOutputPlanner planner,
        IReadOnlyList<OutputPlanRequest> requests,
        IReadOnlyCollection<string>? reservedPaths = null,
        Func<string, bool>? temporaryExists = null)
    {
        ArgumentNullException.ThrowIfNull(planner);
        ArgumentNullException.ThrowIfNull(requests);

        var plans = new List<OutputPlan>(requests.Count);
        var used = new HashSet<string>(PathComparer);
        if (reservedPaths is not null)
        {
            foreach (var reserved in reservedPaths)
            {
                used.Add(Path.GetFullPath(reserved));
            }
        }

        var partExists = temporaryExists ?? File.Exists;

        foreach (var request in requests)
        {
            for (var attempt = 0; ; attempt++)
            {
                if (attempt >= MaximumAttempts)
                {
                    throw new VideoConfigurationException(
                        $"无法为批次内 {requests.Count} 个文件找到唯一的输出文件名，请修改文件名模板。");
                }

                var template = attempt == 0
                    ? request.FileNameTemplate
                    : $"{request.FileNameTemplate} ({attempt + 1})";

                OutputPlan plan;
                try
                {
                    plan = planner.Plan(request with { FileNameTemplate = template });
                }
                catch (Exception exception) when (exception is FormatException or IOException
                    or ArgumentException or NotSupportedException)
                {
                    throw new VideoConfigurationException(
                        $"无法规划输出路径：{exception.Message}",
                        exception);
                }

                var key = Path.GetFullPath(plan.OutputPath);
                if (used.Contains(key) || partExists(plan.TemporaryPath))
                {
                    continue;
                }

                used.Add(key);
                plans.Add(plan);
                break;
            }
        }

        return plans;
    }
}
