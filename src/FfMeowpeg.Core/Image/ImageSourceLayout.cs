namespace FfMeowpeg.Core.Image;

public enum ImageMirrorDisabledReason
{
    None,
    NoSources,
    NoCommonRoot,
    RootIsFileSystemRoot,
    OutputInsideSourceTree,
    SourcesAreFlat,
    InvalidOutputDirectory
}

public sealed record ImageSourceEntry(string InputPath, string RelativeDirectory);

/// <summary>
/// Result of analysing a batch's source folders. Mirrors the semantics agreed with the other pages:
/// the nearest common ancestor is the mirror root, a flat import has no structure to preserve, and the
/// output directory may never sit inside the source tree.
/// </summary>
public sealed record ImageSourceLayout(
    IReadOnlyList<ImageSourceEntry> Entries,
    string? MirrorRoot,
    bool HasNestedSources,
    bool OutputInsideSourceTree,
    bool CanMirror,
    ImageMirrorDisabledReason DisabledReason,
    string DisabledReasonText)
{
    public string GetRelativeSubdirectory(string inputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        var fullPath = Path.GetFullPath(inputPath);
        foreach (var entry in Entries)
        {
            if (string.Equals(Path.GetFullPath(entry.InputPath), fullPath, PathComparison))
            {
                return entry.RelativeDirectory;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Joins the output directory, the mirrored subfolder and the new file name, and refuses any result
    /// that would escape the output directory.
    /// </summary>
    public string BuildOutputPath(string outputDirectory, string inputPath, string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var root = Path.GetFullPath(outputDirectory);
        var relative = CanMirror ? GetRelativeSubdirectory(inputPath) : string.Empty;
        var combined = Path.GetFullPath(
            relative.Length == 0
                ? Path.Combine(root, fileName)
                : Path.Combine(root, relative, fileName));
        var check = Path.GetRelativePath(root, combined);
        if (Path.IsPathRooted(check)
            || check == ".."
            || check.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || check.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"输出路径“{combined}”逃出了输出目录“{root}”。");
        }

        return combined;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}

/// <summary>
/// Works out the mirror root for a batch so the page can rebuild the folder layout under the output
/// directory. A single folder is its own root; different drives, a drive root, or an output directory
/// inside the source tree fall back to a flat layout with an explicit reason.
/// </summary>
public static class ImageSourceLayoutResolver
{
    public static ImageSourceLayout Analyze(IEnumerable<string> sourcePaths, string? outputDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);

        var fullPaths = sourcePaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(PathComparer)
            .ToList();

        if (fullPaths.Count == 0)
        {
            return Disabled(
                [],
                ImageMirrorDisabledReason.NoSources,
                "没有导入文件。",
                foreachPath: null);
        }

        var directories = fullPaths
            .Select(path => Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(path) ?? string.Empty))
            .ToList();

        var roots = directories
            .Select(Path.GetPathRoot)
            .Select(root => root ?? string.Empty)
            .Distinct(PathComparer)
            .ToList();

        if (roots.Count != 1 || roots[0].Length == 0)
        {
            return Disabled(
                fullPaths,
                ImageMirrorDisabledReason.NoCommonRoot,
                "文件来自不同盘符或网络位置，无法保留目录结构，已改为扁平输出。",
                path => new ImageSourceEntry(path, string.Empty));
        }

        var common = CommonAncestor(directories);
        var filesystemRoot = Path.TrimEndingDirectorySeparator(roots[0]);

        if (string.Equals(common, filesystemRoot, PathComparison))
        {
            return Disabled(
                fullPaths,
                ImageMirrorDisabledReason.RootIsFileSystemRoot,
                "公共根目录是盘符根，保留目录结构会带入完整路径，已改为扁平输出。",
                path => new ImageSourceEntry(path, string.Empty));
        }

        var entries = fullPaths
            .Select(path =>
            {
                var directory = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(path) ?? string.Empty);
                var relative = Path.GetRelativePath(common, directory);
                return new ImageSourceEntry(path, relative == "." ? string.Empty : relative);
            })
            .ToList();

        var hasNestedSources = entries.Any(entry => entry.RelativeDirectory.Length > 0);

        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            var fullOutput = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
            var insideMirrorRoot = IsSameOrUnder(fullOutput, common);
            var insideSourceDirectory = directories.Any(directory => IsSameOrUnder(fullOutput, directory));
            if (insideMirrorRoot || insideSourceDirectory)
            {
                return new ImageSourceLayout(
                    entries,
                    common,
                    hasNestedSources,
                    OutputInsideSourceTree: true,
                    CanMirror: false,
                    ImageMirrorDisabledReason.OutputInsideSourceTree,
                    "输出目录位于源文件夹结构之内，保留目录结构可能覆盖源文件，已改为扁平输出。");
            }
        }

        if (!hasNestedSources)
        {
            // Flat imports are structurally mirrorable but the mirror has no effect; the UI disables the
            // switch through HasNestedSources, which keeps the flag aligned with the shared contract.
            return new ImageSourceLayout(
                entries,
                common,
                HasNestedSources: false,
                OutputInsideSourceTree: false,
                CanMirror: true,
                ImageMirrorDisabledReason.SourcesAreFlat,
                "所有文件都在同一个目录，没有子文件夹需要保留。");
        }

        return new ImageSourceLayout(
            entries,
            common,
            HasNestedSources: true,
            OutputInsideSourceTree: false,
            CanMirror: true,
            ImageMirrorDisabledReason.None,
            "保留子文件夹结构。");
    }

    /// <summary>
    /// Non-throwing wrapper for UI use: an invalid or over-long output directory must not escape into a
    /// dispatcher timer callback. The fallback layout is flat so the page keeps working while it shows
    /// the error.
    /// </summary>
    public static bool TryAnalyze(
        IEnumerable<string> sourcePaths,
        string? outputDirectory,
        out ImageSourceLayout layout,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);

        try
        {
            layout = Analyze(sourcePaths, outputDirectory);
            error = null;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException
            or NotSupportedException or System.Security.SecurityException)
        {
            error = exception.Message;
            var entries = sourcePaths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => new ImageSourceEntry(SafeFullPath(path), string.Empty))
                .ToList();
            layout = new ImageSourceLayout(
                entries,
                MirrorRoot: null,
                HasNestedSources: false,
                OutputInsideSourceTree: false,
                CanMirror: false,
                ImageMirrorDisabledReason.InvalidOutputDirectory,
                $"输出目录无效：{exception.Message}");
            return false;
        }
    }

    private static string SafeFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return path;
        }
    }

    private static ImageSourceLayout Disabled(
        IReadOnlyList<string> paths,
        ImageMirrorDisabledReason reason,
        string text,
        Func<string, ImageSourceEntry>? foreachPath)
    {
        var entries = paths
            .Select(path => foreachPath?.Invoke(path) ?? new ImageSourceEntry(path, string.Empty))
            .ToList();
        return new ImageSourceLayout(
            entries,
            MirrorRoot: null,
            HasNestedSources: false,
            OutputInsideSourceTree: false,
            CanMirror: false,
            reason,
            text);
    }

    private static string CommonAncestor(IReadOnlyList<string> directories)
    {
        var candidate = directories[0];
        foreach (var directory in directories.Skip(1))
        {
            while (!IsSameOrUnder(directory, candidate))
            {
                var parent = Path.GetDirectoryName(candidate);
                if (string.IsNullOrEmpty(parent)
                    || string.Equals(Path.TrimEndingDirectorySeparator(parent), candidate, PathComparison))
                {
                    return Path.TrimEndingDirectorySeparator(Path.GetPathRoot(candidate) ?? candidate);
                }

                candidate = Path.TrimEndingDirectorySeparator(parent);
            }
        }

        return candidate;
    }

    private static bool IsSameOrUnder(string path, string root)
    {
        if (string.Equals(path, root, PathComparison))
        {
            return true;
        }

        var relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative))
        {
            return false;
        }

        return relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
