using System.Text.RegularExpressions;
using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Image;

public sealed record ImageFrameSequenceTarget(string PatternPath, OutputPlanAction Action);

/// <summary>
/// Resolves where a video's frame sequence goes and applies the batch conflict policy to the numbered
/// pattern. The pattern stays inside the output directory (mirrored subfolder included) and is never
/// allowed to escape it.
/// </summary>
public static class ImageFrameSequencePlanner
{
    private static readonly Regex Placeholder = new(
        "%0?\\d*d",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static ImageFrameSequenceTarget Plan(
        ImageSourceLayout layout,
        string outputDirectory,
        string inputPath,
        string patternFileName,
        OutputConflictPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(patternFileName);

        if (!Placeholder.IsMatch(patternFileName))
        {
            throw new ArgumentException(
                $"帧序列输出需要 printf 占位符（例如 frame_%05d.png），当前为“{patternFileName}”。",
                nameof(patternFileName));
        }

        var patternPath = layout.BuildOutputPath(outputDirectory, inputPath, patternFileName);
        var exists = HasMatchingFile(patternPath);

        return policy switch
        {
            OutputConflictPolicy.Fail when exists => throw new IOException(
                $"帧序列输出已存在：{patternPath}。请改用“自动改名”“覆盖”或“跳过”。"),
            OutputConflictPolicy.Skip when exists =>
                new ImageFrameSequenceTarget(patternPath, OutputPlanAction.Skip),
            OutputConflictPolicy.Overwrite when exists =>
                new ImageFrameSequenceTarget(patternPath, OutputPlanAction.Overwrite),
            OutputConflictPolicy.Rename when exists =>
                new ImageFrameSequenceTarget(
                    FindAvailablePattern(layout, outputDirectory, inputPath, patternFileName),
                    OutputPlanAction.Write),
            OutputConflictPolicy.Fail or OutputConflictPolicy.Skip
                or OutputConflictPolicy.Overwrite or OutputConflictPolicy.Rename =>
                new ImageFrameSequenceTarget(patternPath, OutputPlanAction.Write),
            _ => throw new ArgumentOutOfRangeException(nameof(policy), policy, "Unknown conflict policy."),
        };
    }

    private static string FindAvailablePattern(
        ImageSourceLayout layout,
        string outputDirectory,
        string inputPath,
        string patternFileName)
    {
        var directory = Path.GetDirectoryName(patternFileName) ?? string.Empty;
        var fileName = Path.GetFileName(patternFileName);
        var dot = fileName.LastIndexOf('.');
        var stem = dot <= 0 ? fileName : fileName[..dot];
        var extension = dot <= 0 ? string.Empty : fileName[dot..];

        for (var index = 2; index < 10000; index++)
        {
            var candidateName = Path.Combine(directory, $"{stem} ({index}){extension}");
            var candidatePath = layout.BuildOutputPath(outputDirectory, inputPath, candidateName);
            if (!HasMatchingFile(candidatePath))
            {
                return candidatePath;
            }
        }

        throw new IOException($"帧序列输出名冲突，无法为“{patternFileName}”找到可用名称。");
    }

    private static bool HasMatchingFile(string patternPath)
    {
        var directory = Path.GetDirectoryName(patternPath) ?? string.Empty;
        if (directory.Length == 0 || !Directory.Exists(directory))
        {
            return false;
        }

        var wildcard = Placeholder.Replace(Path.GetFileName(patternPath), "*");
        return Directory.EnumerateFiles(directory, wildcard, SearchOption.TopDirectoryOnly).Any();
    }
}
