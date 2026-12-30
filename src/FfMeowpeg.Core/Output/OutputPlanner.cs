using System.Text;
using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Output;

/// <summary>
/// Resolves output file names from a template, mirrors input folders when configured and
/// applies the conflict policy. Plans never touch the output file itself; writing goes to
/// <see cref="OutputPlan.TemporaryPath"/> and is promoted by <see cref="OutputCommitter"/>.
/// </summary>
public sealed class OutputPlanner : IOutputPlanner
{
    private static readonly char[] InvalidFileNameChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    private static readonly string[] ReservedFileNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    private const string TemporarySuffix = ".part";
    private const int MaximumFileNameLength = 180;

    private readonly IOutputFileSystem _fileSystem;
    private readonly OutputPlannerOptions _options;

    /// <summary>
    /// Returns the temporary path a job writes to before <see cref="OutputCommitter"/> promotes it.
    /// </summary>
    /// <remarks>
    /// The container extension stays last (<c>clip.mp4</c> becomes <c>clip.part.mp4</c>) so ffmpeg can
    /// still choose the muxer from the file name; a name without an extension only gets <c>.part</c>
    /// appended. Only the last extension counts as the container, so <c>a.tar.gz</c> becomes
    /// <c>a.tar.part.gz</c> and a dotfile such as <c>.hidden</c> becomes <c>.hidden.part</c>. The
    /// directory part is preserved.
    /// </remarks>
    public static string GetTemporaryPath(string outputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var directory = Path.GetDirectoryName(outputPath);
        var fileName = Path.GetFileName(outputPath);
        if (fileName.Length == 0)
        {
            throw new ArgumentException(
                $"Output path has no file name: {outputPath}",
                nameof(outputPath));
        }

        var extension = Path.GetExtension(fileName);
        if (extension.Length == fileName.Length)
        {
            // ".hidden" is a name, not an extension.
            extension = string.Empty;
        }

        var temporaryName = extension.Length == 0
            ? fileName + TemporarySuffix
            : fileName[..^extension.Length] + TemporarySuffix + extension;

        return string.IsNullOrEmpty(directory) ? temporaryName : Path.Combine(directory, temporaryName);
    }

    public OutputPlanner()
        : this(new PhysicalOutputFileSystem(), new OutputPlannerOptions())
    {
    }

    public OutputPlanner(IOutputFileSystem fileSystem, OutputPlannerOptions? options = null)
    {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _options = options ?? new OutputPlannerOptions();
    }

    public OutputPlan Plan(OutputPlanRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.InputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.OutputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FileNameTemplate);

        var extension = NormalizeExtension(request.OutputExtension);
        var fileName = BuildFileName(request, extension);
        var directory = ResolveDirectory(request.InputPath, request.OutputDirectory);
        var outputPath = Path.Combine(directory, fileName);

        var action = OutputPlanAction.Write;
        switch (request.ConflictPolicy)
        {
            case OutputConflictPolicy.Fail:
                if (_fileSystem.FileExists(outputPath))
                {
                    throw new IOException($"Output file already exists: {outputPath}");
                }

                break;

            case OutputConflictPolicy.Overwrite:
                action = OutputPlanAction.Overwrite;
                break;

            case OutputConflictPolicy.Rename:
                outputPath = FindAvailablePath(directory, fileName);
                break;

            case OutputConflictPolicy.Skip:
                // A zero-byte target is treated as an interrupted leftover and rewritten.
                if (_fileSystem.FileExists(outputPath) && _fileSystem.GetFileLength(outputPath) > 0)
                {
                    action = OutputPlanAction.Skip;
                }

                break;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(request),
                    request.ConflictPolicy,
                    "Unknown output conflict policy.");
        }

        return new OutputPlan(outputPath, GetTemporaryPath(outputPath), action);
    }

    private static string BuildFileName(OutputPlanRequest request, string extension)
    {
        var inputFileName = Path.GetFileName(request.InputPath);
        var values = new TemplateValues(
            Name: Path.GetFileNameWithoutExtension(request.InputPath),
            FileName: inputFileName,
            Extension: Path.GetExtension(request.InputPath).TrimStart('.'),
            Parent: ParentDirectoryName(request.InputPath));

        var rendered = RenderTemplate(request.FileNameTemplate, values);
        var sanitized = SanitizeFileName(rendered);
        if (sanitized.Length == 0)
        {
            sanitized = "output";
        }

        return sanitized.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
            ? sanitized
            : sanitized + extension;
    }

    private static string RenderTemplate(string template, TemplateValues values)
    {
        var builder = new StringBuilder(template.Length);
        for (var index = 0; index < template.Length; index++)
        {
            var current = template[index];
            if (current is not ('{' or '}'))
            {
                builder.Append(current);
                continue;
            }

            if (index + 1 < template.Length && template[index + 1] == current)
            {
                builder.Append(current);
                index++;
                continue;
            }

            if (current == '}')
            {
                throw new FormatException(
                    $"Unexpected '}}' in output name template '{template}' at position {index}.");
            }

            var end = template.IndexOf('}', index + 1);
            if (end < 0)
            {
                throw new FormatException(
                    $"Unclosed '{{' in output name template '{template}' at position {index}.");
            }

            var variable = template[(index + 1)..end];
            builder.Append(variable switch
            {
                "name" => values.Name,
                "filename" => values.FileName,
                "ext" => values.Extension,
                "parent" => values.Parent,
                _ => throw new FormatException(
                    $"Unknown output name variable '{{{variable}}}' in template '{template}'."),
            });
            index = end;
        }

        return builder.ToString();
    }

    private static string SanitizeFileName(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var character in name)
        {
            builder.Append(char.IsControl(character) || Array.IndexOf(InvalidFileNameChars, character) >= 0
                ? '_'
                : character);
        }

        var sanitized = builder.ToString().TrimEnd(' ', '.');
        if (sanitized.Length > MaximumFileNameLength)
        {
            sanitized = sanitized[..MaximumFileNameLength].TrimEnd(' ', '.');
        }

        if (sanitized.Length == 0)
        {
            return string.Empty;
        }

        var lastDot = sanitized.LastIndexOf('.');
        var stem = lastDot <= 0 ? sanitized : sanitized[..lastDot];
        return ReservedFileNames.Contains(stem, StringComparer.OrdinalIgnoreCase)
            ? "_" + sanitized
            : sanitized;
    }

    private static string NormalizeExtension(string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);
        var trimmed = extension.Trim().TrimStart('.');
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Output extension is empty.", nameof(extension));
        }

        if (trimmed.IndexOfAny(InvalidFileNameChars) >= 0 || trimmed.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException(
                $"Output extension '{extension}' contains invalid characters.",
                nameof(extension));
        }

        return "." + trimmed.ToLowerInvariant();
    }

    private static string ParentDirectoryName(string inputPath)
    {
        var directory = Path.GetDirectoryName(inputPath);
        return string.IsNullOrEmpty(directory) ? string.Empty : Path.GetFileName(directory);
    }

    private string ResolveDirectory(string inputPath, string outputDirectory)
    {
        if (!_options.MirrorSubdirectories || string.IsNullOrWhiteSpace(_options.MirrorRoot))
        {
            return outputDirectory;
        }

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_options.MirrorRoot));
        var inputDirectory = Path.GetDirectoryName(Path.GetFullPath(inputPath));
        if (inputDirectory is null)
        {
            return outputDirectory;
        }

        var relative = Path.GetRelativePath(root, inputDirectory);

        // Different roots (other drive/UNC share) make GetRelativePath return the
        // absolute directory; combining that would discard the output directory.
        if (Path.IsPathRooted(relative) || relative == ".")
        {
            return outputDirectory;
        }

        if (relative.StartsWith("..", StringComparison.Ordinal)
            && (relative.Length == 2 || relative[2] is '/' or '\\'))
        {
            return outputDirectory;
        }

        return Path.Combine(outputDirectory, relative);
    }

    private string FindAvailablePath(string directory, string fileName)
    {
        var candidate = Path.Combine(directory, fileName);
        if (!_fileSystem.FileExists(candidate))
        {
            return candidate;
        }

        var stemEnd = fileName.LastIndexOf('.');
        var stem = stemEnd <= 0 ? fileName : fileName[..stemEnd];
        var extension = stemEnd <= 0 ? string.Empty : fileName[stemEnd..];

        for (var index = 2; index < 10000; index++)
        {
            candidate = Path.Combine(directory, $"{stem} ({index}){extension}");
            if (!_fileSystem.FileExists(candidate))
            {
                return candidate;
            }
        }

        throw new IOException($"Could not find an available output name for '{fileName}' in '{directory}'.");
    }

    private sealed record TemplateValues(string Name, string FileName, string Extension, string Parent);
}
