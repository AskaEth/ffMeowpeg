namespace FfMeowpeg.Core.Other;

public enum MirrorDisabledReason
{
    None,
    NoSources,
    NoCommonRoot,
    RootIsFileSystemRoot,
    OutputInsideSourceTree,
    SourcesAreFlat
}

/// <summary>
/// Result of analysing how a batch of imported files maps onto the output directory. <see cref="Root"/>
/// is the nearest common ancestor directory; <see cref="CanMirror"/> says whether mirroring is
/// structurally possible, while <see cref="HasNestedSources"/> says whether it would change anything.
/// </summary>
public sealed record MirrorRootAnalysis(
    string? Root,
    bool HasNestedSources,
    bool OutputInsideSourceTree,
    bool CanMirror,
    MirrorDisabledReason Reason);

/// <summary>
/// Computes the mirror root for a batch import and turns one source path into its output path.
/// </summary>
/// <remarks>
/// The page calls this before it queues a job; conflict renaming and the temporary <c>.part</c> file
/// stay with <see cref="Contracts.IOutputPlanner"/> and the job queue.
/// </remarks>
public static class OutputMirrorPlanner
{
    /// <summary>
    /// Analyses the batch. Mirroring is refused when the files span volumes, when the only common
    /// ancestor is a drive/share root, or when the output directory sits inside the source tree
    /// (which would let a job write over its own inputs).
    /// </summary>
    public static MirrorRootAnalysis Analyze(IReadOnlyList<string> sourcePaths, string? outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        if (sourcePaths.Count == 0)
        {
            return new MirrorRootAnalysis(null, false, false, false, MirrorDisabledReason.NoSources);
        }

        var directories = new List<string>(sourcePaths.Count);
        foreach (var path in sourcePaths)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            directories.Add(DirectoryOf(path));
        }

        var root = FindCommonRoot(directories);
        var output = string.IsNullOrWhiteSpace(outputDirectory) ? null : FullDirectory(outputDirectory);
        var insideSourceTree = output is not null
            && (directories.Any(directory => IsSameOrDescendant(output, directory))
                || (root is not null && IsSameOrDescendant(output, root)));

        var rootIsFileSystemRoot = root is not null && IsFileSystemRoot(root);
        var hasNested = root is not null
            && sourcePaths.Any(path => GetRelativeSubdirectory(path, root).Length > 0);

        var reason = MirrorDisabledReason.None;
        var canMirror = true;
        if (root is null)
        {
            canMirror = false;
            reason = MirrorDisabledReason.NoCommonRoot;
        }
        else if (rootIsFileSystemRoot)
        {
            canMirror = false;
            reason = MirrorDisabledReason.RootIsFileSystemRoot;
        }
        else if (insideSourceTree)
        {
            canMirror = false;
            reason = MirrorDisabledReason.OutputInsideSourceTree;
        }
        else if (!hasNested)
        {
            reason = MirrorDisabledReason.SourcesAreFlat;
        }

        return new MirrorRootAnalysis(root, hasNested, insideSourceTree, canMirror, reason);
    }

    /// <summary>
    /// The directory of <paramref name="sourcePath"/> relative to <paramref name="mirrorRoot"/>,
    /// or an empty string when the file sits directly in the root.
    /// </summary>
    public static string GetRelativeSubdirectory(string sourcePath, string mirrorRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(mirrorRoot);

        var relative = Path.GetRelativePath(FullDirectory(mirrorRoot), DirectoryOf(sourcePath));
        if (relative == ".")
        {
            return string.Empty;
        }

        if (Path.IsPathRooted(relative) || relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"'{sourcePath}' is not below the mirror root '{mirrorRoot}'.",
                nameof(sourcePath));
        }

        return relative;
    }

    public static string BuildOutputPath(string outputDirectory, string? relativeSubdirectory, string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var baseDirectory = Path.GetFullPath(outputDirectory);
        var candidate = Path.GetFullPath(string.IsNullOrEmpty(relativeSubdirectory)
            ? Path.Combine(baseDirectory, fileName)
            : Path.Combine(baseDirectory, relativeSubdirectory, fileName));

        // Public entry point: never let a caller-provided relative path escape the output directory
        // (for example "..\..\x" or a rooted path that Path.Combine would otherwise take over).
        var relativeCheck = Path.GetRelativePath(baseDirectory, candidate);
        if (Path.IsPathRooted(relativeCheck)
            || relativeCheck == ".."
            || relativeCheck.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || relativeCheck.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Relative subdirectory '{relativeSubdirectory}' escapes the output directory.",
                nameof(relativeSubdirectory));
        }

        return candidate;
    }

    private static string? FindCommonRoot(IReadOnlyList<string> directories)
    {
        var split = directories.Select(path => Split(path)).ToList();
        var first = split[0];
        if (split.Any(parts => !string.Equals(parts.Prefix, first.Prefix, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var common = new List<string>();
        var shortest = split.Min(parts => parts.Segments.Length);
        for (var index = 0; index < shortest; index++)
        {
            var segment = first.Segments[index];
            if (split.All(parts => string.Equals(parts.Segments[index], segment, StringComparison.OrdinalIgnoreCase)))
            {
                common.Add(segment);
                continue;
            }

            break;
        }

        var separator = Path.DirectorySeparatorChar;
        var prefix = first.Prefix;
        if (common.Count == 0)
        {
            return prefix.EndsWith(separator) ? prefix : prefix + separator;
        }

        var joined = string.Join(separator, common);
        return prefix.EndsWith(separator) ? prefix + joined : prefix + separator + joined;
    }

    private static (string Prefix, string[] Segments) Split(string fullPath)
    {
        var pathRoot = Path.GetPathRoot(fullPath) ?? string.Empty;
        var remainder = fullPath[pathRoot.Length..].Trim('\\', '/');
        var segments = remainder.Length == 0
            ? []
            : remainder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var prefix = pathRoot.TrimEnd('\\', '/');
        return (prefix.Length == 0 ? pathRoot : prefix, segments);
    }

    private static bool IsFileSystemRoot(string directory)
    {
        var root = Path.GetPathRoot(directory);
        return root is not null
            && string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)),
                StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSameOrDescendant(string candidate, string directory)
    {
        var normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        var normalizedDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (string.Equals(normalizedCandidate, normalizedDirectory, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return normalizedCandidate.StartsWith(
                normalizedDirectory + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase)
            || normalizedCandidate.StartsWith(
                normalizedDirectory + Path.AltDirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
    }

    private static string DirectoryOf(string path) =>
        Path.GetDirectoryName(Path.GetFullPath(path))
        ?? throw new ArgumentException($"'{path}' has no parent directory.", nameof(path));

    private static string FullDirectory(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
