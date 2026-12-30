namespace FfMeowpeg.Core.Video;

public enum MirrorDisabledReason
{
    None,
    NoFiles,
    NoCommonRoot,
    RootIsFileSystemRoot,
    SourcesAreFlat,
    OutputInsideSourceTree,
    DisabledByUser,
}

/// <summary>Mirror-root decision for the files currently imported by a page.</summary>
public sealed record MirrorPlan(
    string? MirrorRoot,
    bool CanMirror,
    MirrorDisabledReason Reason,
    bool HasNestedSources,
    string? Message)
{
    public bool OutputInsideSourceTree => Reason == MirrorDisabledReason.OutputInsideSourceTree;
}

/// <summary>
/// Computes the common source root of a batch and mirrors each file's source sub-directory under the
/// output directory.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Analyze"/> uses the deepest common directory of every imported file as <see cref="MirrorPlan.MirrorRoot"/>.
/// Mirroring is refused when the files share no volume (different drives or UNC shares), when the common root is
/// a volume root (<c>D:\</c>, <c>\\server\share\</c>), when there are no sub-directories to preserve, or when the
/// output directory lies inside the mirror root — the last case would write next to and possibly overwrite source
/// files. The caller then falls back to flat output.
/// </para>
/// <para>
/// The mirror root covers all imported files, so removing files can move it and adding files can only move it
/// upwards. Conflict policy and temporary files stay with <c>IOutputPlanner</c>; this helper only resolves paths,
/// and <see cref="BuildOutputPath"/> refuses a result that would escape the output directory.
/// </para>
/// </remarks>
public static class OutputMirror
{
    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static MirrorPlan Analyze(
        IReadOnlyList<string> sourcePaths,
        string outputDirectory,
        bool preserveStructure = true)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

        if (sourcePaths.Count == 0)
        {
            return new MirrorPlan(null, false, MirrorDisabledReason.NoFiles, false, null);
        }

        var directories = sourcePaths.Select(path => DirectoryOf(FullPath(path))).ToArray();
        var root = FindCommonRoot(directories);
        if (root is null)
        {
            return new MirrorPlan(
                null,
                false,
                MirrorDisabledReason.NoCommonRoot,
                false,
                "导入的文件不在同一个磁盘或共享路径上，已关闭“保留子文件夹结构”。");
        }

        if (IsFileSystemRoot(root))
        {
            return new MirrorPlan(
                null,
                false,
                MirrorDisabledReason.RootIsFileSystemRoot,
                false,
                "公共根目录是磁盘根目录，已关闭“保留子文件夹结构”。");
        }

        var hasNestedSources = directories.Any(directory => !PathEquals(directory, root));
        if (!hasNestedSources)
        {
            return new MirrorPlan(root, false, MirrorDisabledReason.SourcesAreFlat, false, null);
        }

        if (IsSameOrDescendant(root, FullPath(outputDirectory)))
        {
            return new MirrorPlan(
                root,
                false,
                MirrorDisabledReason.OutputInsideSourceTree,
                true,
                "输出目录位于素材目录内，已关闭“保留子文件夹结构”以避免覆盖源文件。请把输出目录改到素材目录之外。");
        }

        if (!preserveStructure)
        {
            return new MirrorPlan(root, false, MirrorDisabledReason.DisabledByUser, true, null);
        }

        return new MirrorPlan(root, true, MirrorDisabledReason.None, true, null);
    }

    /// <summary>
    /// Source sub-directory relative to the mirror root (empty for a file directly under the root). The result never
    /// starts with a parent-directory segment, so it cannot escape the output directory when combined.
    /// </summary>
    public static string GetRelativeSubdirectory(string sourcePath, MirrorPlan plan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(plan);

        if (plan.MirrorRoot is null)
        {
            return string.Empty;
        }

        var relative = Path.GetRelativePath(plan.MirrorRoot, DirectoryOf(FullPath(sourcePath)));
        return IsOutside(relative) ? string.Empty : relative == "." ? string.Empty : relative;
    }

    /// <summary>Source path relative to the mirror root, used for the file list and tooltips.</summary>
    public static string GetRelativePath(string sourcePath, MirrorPlan? plan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        if (plan?.MirrorRoot is null)
        {
            return Path.GetFileName(sourcePath);
        }

        var relative = Path.GetRelativePath(plan.MirrorRoot, FullPath(sourcePath));
        return IsOutside(relative) ? Path.GetFileName(sourcePath) : relative;
    }

    /// <summary>Output directory for one source: output root plus its mirrored sub-directory.</summary>
    public static string BuildOutputDirectory(string sourcePath, string outputDirectory, MirrorPlan plan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(plan);

        var target = FullPath(outputDirectory);
        if (!plan.CanMirror)
        {
            return target;
        }

        var subdirectory = GetRelativeSubdirectory(sourcePath, plan);
        return subdirectory.Length == 0 ? target : Path.Combine(target, subdirectory);
    }

    /// <summary>
    /// Output file path for one source: mirrored directory plus the new file name. Throws when the result would
    /// escape the output directory.
    /// </summary>
    public static string BuildOutputPath(
        string sourcePath,
        string outputDirectory,
        string fileName,
        MirrorPlan plan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var directory = BuildOutputDirectory(sourcePath, outputDirectory, plan);
        var candidate = Path.Combine(directory, Path.GetFileName(fileName));
        var outputRoot = Path.TrimEndingDirectorySeparator(FullPath(outputDirectory));
        var full = Path.GetFullPath(candidate);
        if (!IsSameOrDescendant(outputRoot, full))
        {
            throw new VideoConfigurationException(
                $"输出路径“{full}”会逃出输出目录“{outputRoot}”，已中止。请检查镜像根目录与文件名模板。");
        }

        return full;
    }

    private static bool IsOutside(string relative) =>
        relative.StartsWith("..", StringComparison.Ordinal)
        || Path.IsPathRooted(relative);

    private static string? FindCommonRoot(IReadOnlyList<string> directories)
    {
        var volume = Path.GetPathRoot(directories[0]);
        if (string.IsNullOrEmpty(volume))
        {
            return null;
        }

        var common = SplitRelative(volume, directories[0]);
        for (var index = 1; index < directories.Count; index++)
        {
            var directory = directories[index];
            if (!string.Equals(Path.GetPathRoot(directory), volume, PathComparison))
            {
                return null;
            }

            var other = SplitRelative(volume, directory);
            var shared = 0;
            while (shared < common.Count
                && shared < other.Count
                && string.Equals(common[shared], other[shared], PathComparison))
            {
                shared++;
            }

            common = common.Take(shared).ToList();
        }

        var root = volume;
        foreach (var segment in common)
        {
            root = Path.Combine(root, segment);
        }

        return Path.TrimEndingDirectorySeparator(root);
    }

    private static List<string> SplitRelative(string volume, string directory)
    {
        if (directory.Length <= volume.Length)
        {
            return [];
        }

        return directory[volume.Length..]
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .ToList();
    }

    private static bool IsFileSystemRoot(string path)
    {
        var root = Path.GetPathRoot(path);
        return !string.IsNullOrEmpty(root)
            && string.Equals(
                Path.TrimEndingDirectorySeparator(path),
                Path.TrimEndingDirectorySeparator(root),
                PathComparison);
    }

    private static bool IsSameOrDescendant(string ancestor, string candidate)
    {
        var ancestorPath = Path.TrimEndingDirectorySeparator(FullPath(ancestor));
        var candidatePath = Path.TrimEndingDirectorySeparator(FullPath(candidate));
        if (string.Equals(ancestorPath, candidatePath, PathComparison))
        {
            return true;
        }

        return candidatePath.StartsWith(ancestorPath + Path.DirectorySeparatorChar, PathComparison)
            || candidatePath.StartsWith(ancestorPath + Path.AltDirectorySeparatorChar, PathComparison);
    }

    private static bool PathEquals(string left, string right) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(FullPath(left)),
            Path.TrimEndingDirectorySeparator(FullPath(right)),
            PathComparison);

    private static string DirectoryOf(string fullPath) =>
        Path.GetDirectoryName(fullPath) ?? fullPath;

    private static string FullPath(string path) => Path.GetFullPath(path);
}
