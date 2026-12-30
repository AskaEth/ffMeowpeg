namespace FfMeowpeg.Core.Audio;

/// <summary>The common source root used to mirror subfolders, or why mirroring is unavailable.</summary>
public sealed record SourceRoot(string? Root, bool HasNestedSources, string? DisabledReason);

/// <summary>
/// Output plan for one batch: the flat output directory, optionally refined by the common source root.
/// The plan is computed on the UI side while conflict handling and <c>.part</c> promotion stay in
/// <see cref="Output.IOutputPlanner"/>.
/// </summary>
public sealed record SourceMirrorPlan(
    string OutputDirectory,
    string? MirrorRoot,
    bool CanMirror,
    string? DisabledReason)
{
    public bool HasNestedSources { get; init; }

    public string BuildOutputPath(string sourcePath, string fileName, string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);

        if (Path.IsPathRooted(fileName)
            || fileName != Path.GetFileName(fileName)
            || fileName.Contains('/')
            || fileName.Contains('\\')
            || fileName is "." or "..")
        {
            throw new ArgumentException(
                "File name must be a plain name without a root or directory separators.",
                nameof(fileName));
        }

        if (!extension.StartsWith('.')
            || Path.IsPathRooted(extension)
            || extension.Contains('/')
            || extension.Contains('\\'))
        {
            throw new ArgumentException(
                "Extension must start with '.' and must not contain a path.",
                nameof(extension));
        }

        var targetDirectory = OutputDirectory;
        if (CanMirror && MirrorRoot is { } root)
        {
            var sourceDirectory = Path.GetDirectoryName(Path.GetFullPath(sourcePath));
            if (sourceDirectory is not null)
            {
                var relative = Path.GetRelativePath(root, sourceDirectory);
                if (!string.IsNullOrEmpty(relative)
                    && relative != "."
                    && !relative.StartsWith("..", StringComparison.Ordinal)
                    && !Path.IsPathRooted(relative))
                {
                    targetDirectory = Path.Combine(OutputDirectory, relative);
                }
            }
        }

        return Path.Combine(targetDirectory, fileName + extension);
    }

    public static SourceMirrorPlan Flat(string outputDirectory) =>
        new(Path.GetFullPath(outputDirectory), null, false, null);
}

/// <summary>
/// Computes the nearest common ancestor of the imported files and decides whether mirroring it under
/// the output directory is safe. Cross-root batches and unsafe output locations fall back to flat output.
/// </summary>
public static class SourceTreeMirror
{
    private static readonly StringComparison Comparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly StringComparer Comparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static SourceRoot AnalyzeSources(IReadOnlyCollection<string> sourcePaths)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        if (sourcePaths.Count == 0)
        {
            return new SourceRoot(null, false, "尚未导入文件。");
        }

        var directories = sourcePaths
            .Select(path => Path.GetDirectoryName(Path.GetFullPath(path)))
            .Where(directory => !string.IsNullOrEmpty(directory))
            .Select(directory => directory!)
            .Distinct(Comparer)
            .ToList();

        if (directories.Count == 0)
        {
            return new SourceRoot(null, false, "无法解析源文件目录，已改为扁平输出。");
        }

        var root = FindCommonAncestor(directories);
        if (root is null)
        {
            return new SourceRoot(null, false, "源文件跨磁盘或 UNC 路径，无法保留目录结构，已改为扁平输出。");
        }

        var fileSystemRoot = Path.GetPathRoot(root);
        if (fileSystemRoot is not null
            && SamePath(
                Path.TrimEndingDirectorySeparator(root),
                Path.TrimEndingDirectorySeparator(fileSystemRoot)))
        {
            return new SourceRoot(null, false, "公共目录是磁盘或共享根目录，已改为扁平输出。");
        }

        var nested = directories.Any(directory => !SamePath(directory, root));
        return new SourceRoot(root, nested, null);
    }

    public static SourceMirrorPlan Plan(string outputDirectory, IReadOnlyCollection<string> sourcePaths) =>
        Plan(outputDirectory, sourcePaths, AnalyzeSources(sourcePaths));

    /// <summary>
    /// Uses an already computed <paramref name="sourceRoot"/> so a bulk import can analyse the batch once
    /// and reuse the result for every row.
    /// </summary>
    public static SourceMirrorPlan Plan(
        string outputDirectory,
        IReadOnlyCollection<string> sourcePaths,
        SourceRoot sourceRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(sourcePaths);
        ArgumentNullException.ThrowIfNull(sourceRoot);
        var outputFull = Path.GetFullPath(outputDirectory);
        if (sourceRoot.Root is null)
        {
            return new SourceMirrorPlan(outputFull, null, false, sourceRoot.DisabledReason);
        }

        if (IsSameOrDescendant(sourceRoot.Root, outputFull))
        {
            return new SourceMirrorPlan(
                outputFull,
                null,
                false,
                "输出目录位于镜像根之内，已改为扁平输出；扁平输出仍写回该目录，同名文件依赖冲突策略（默认 Rename）避免覆盖，请确认输出目录。");
        }

        var sourcesInsideOutput = sourcePaths.Any(path =>
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            return directory is not null && IsSameOrDescendant(directory, outputFull);
        });
        if (sourcesInsideOutput)
        {
            return new SourceMirrorPlan(
                outputFull,
                null,
                false,
                "输出目录位于源文件目录内，已改为扁平输出；同名文件依赖冲突策略（默认 Rename）避免覆盖源文件，请确认输出目录。");
        }

        return new SourceMirrorPlan(outputFull, sourceRoot.Root, true, null)
        {
            HasNestedSources = sourceRoot.HasNestedSources,
        };
    }

    private static string? FindCommonAncestor(IReadOnlyList<string> directories)
    {
        var candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directories[0]));
        foreach (var directory in directories.Skip(1))
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            while (!IsSameOrDescendant(candidate, path))
            {
                var parent = Path.GetDirectoryName(candidate);
                if (string.IsNullOrEmpty(parent) || SamePath(parent, candidate))
                {
                    return null;
                }

                candidate = Path.TrimEndingDirectorySeparator(parent);
            }
        }

        return candidate;
    }

    private static bool IsSameOrDescendant(string ancestor, string path)
    {
        var normalizedAncestor = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ancestor));
        var normalizedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (SamePath(normalizedAncestor, normalizedPath))
        {
            return true;
        }

        var prefix = normalizedAncestor.EndsWith(Path.DirectorySeparatorChar)
            || normalizedAncestor.EndsWith(Path.AltDirectorySeparatorChar)
                ? normalizedAncestor
                : normalizedAncestor + Path.DirectorySeparatorChar;
        return normalizedPath.StartsWith(prefix, Comparison);
    }

    private static bool SamePath(string left, string right) => string.Equals(left, right, Comparison);
}
