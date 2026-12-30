using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Output;

namespace FfMeowpeg.Core.Image;

public sealed record ImageBatchRequest(
    IReadOnlyList<string> InputPaths,
    string OutputDirectory,
    string FileNameTemplate,
    string OutputExtension,
    OutputConflictPolicy ConflictPolicy = OutputConflictPolicy.Rename,
    bool PreserveStructure = true);

public sealed record ImageBatchItem(
    string InputPath,
    string OutputPath,
    OutputPlanAction Action,
    string RelativeDirectory);

public sealed record ImageBatchPlan(
    IReadOnlyList<ImageBatchItem> Items,
    ImageSourceLayout Layout,
    bool StructurePreserved)
{
    public IReadOnlyList<ImageBatchItem> WritableItems =>
        Items.Where(item => item.Action != OutputPlanAction.Skip).ToList();
}

/// <summary>
/// Plans the concrete output path of every batch file. The page decides the folder layout from
/// <see cref="ImageSourceLayout"/>; this class only joins the mirrored relative folder with the naming
/// template and hands the conflict policy to <see cref="IOutputPlanner"/>. The job queue's own planner
/// then re-plans the single-file path and owns the <c>.part</c> temporary file.
/// </summary>
public sealed class ImageBatchPlanner
{
    private readonly IOutputPlanner planner;

    public ImageBatchPlanner()
        : this(new OutputPlanner())
    {
    }

    public ImageBatchPlanner(IOutputPlanner planner)
    {
        this.planner = planner ?? throw new ArgumentNullException(nameof(planner));
    }

    public ImageBatchPlan Plan(ImageBatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.InputPaths.Count == 0)
        {
            throw new ArgumentException("批量任务没有输入文件。", nameof(request));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.OutputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FileNameTemplate);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.OutputExtension);

        var layout = ImageSourceLayoutResolver.Analyze(request.InputPaths, request.OutputDirectory);
        var preserveStructure = request.PreserveStructure && layout.CanMirror;

        var items = new List<ImageBatchItem>(layout.Entries.Count);
        var planned = new HashSet<string>(PathComparer);
        var sources = new HashSet<string>(PathComparer);
        foreach (var entry in layout.Entries)
        {
            sources.Add(Path.GetFullPath(entry.InputPath));
        }

        foreach (var entry in layout.Entries)
        {
            var directory = request.OutputDirectory;
            if (preserveStructure && entry.RelativeDirectory.Length > 0)
            {
                directory = Path.Combine(directory, entry.RelativeDirectory);
            }

            var plan = planner.Plan(new OutputPlanRequest(
                entry.InputPath,
                directory,
                request.FileNameTemplate,
                request.OutputExtension,
                request.ConflictPolicy));

            var outputPath = plan.OutputPath;
            var action = plan.Action;
            var normalized = Path.GetFullPath(outputPath);
            var inputFullPath = Path.GetFullPath(entry.InputPath);
            var isOwnInput = string.Equals(normalized, inputFullPath, PathComparison);

            if (isOwnInput && action != OutputPlanAction.Skip)
            {
                throw new IOException(
                    $"输出路径与输入相同：“{outputPath}”。Overwrite 不会原地覆盖输入，"
                    + "请修改文件名模板/输出目录，或改用“自动改名”。");
            }

            // Deduplicate before honouring Skip: two same-named inputs must not both claim (and skip)
            // one output when a free " (2)" name exists.
            if (planned.Contains(normalized)
                || (sources.Contains(normalized) && !isOwnInput))
            {
                outputPath = MakeUnique(outputPath, planned, sources);
                action = OutputPlanAction.Write;
                normalized = Path.GetFullPath(outputPath);
            }

            planned.Add(normalized);
            items.Add(new ImageBatchItem(entry.InputPath, outputPath, action, entry.RelativeDirectory));
        }

        return new ImageBatchPlan(items, layout, preserveStructure);
    }

    private static string MakeUnique(string path, HashSet<string> planned, HashSet<string> sources)
    {
        var fullPath = Path.GetFullPath(path);
        if (!planned.Contains(fullPath) && !sources.Contains(fullPath) && !File.Exists(fullPath))
        {
            return path;
        }

        var directory = Path.GetDirectoryName(fullPath) ?? string.Empty;
        var fileName = Path.GetFileName(fullPath);
        var stemEnd = fileName.LastIndexOf('.');
        var stem = stemEnd <= 0 ? fileName : fileName[..stemEnd];
        var extension = stemEnd <= 0 ? string.Empty : fileName[stemEnd..];

        for (var index = 2; index < 10000; index++)
        {
            var candidate = Path.Combine(directory, $"{stem} ({index}){extension}");
            var candidateFull = Path.GetFullPath(candidate);
            if (!planned.Contains(candidateFull)
                && !sources.Contains(candidateFull)
                && !File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new IOException($"批量输出名冲突，无法为“{fileName}”找到可用名称。");
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
