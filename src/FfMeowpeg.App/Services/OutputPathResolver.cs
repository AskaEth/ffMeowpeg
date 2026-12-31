using System.IO;
using System.Security;

namespace FfMeowpeg.App.Services;

/// <summary>Which input supplied the effective output directory.</summary>
public enum OutputDirectorySource
{
    Global,
    Local,
    SourceDirectory,
    FallbackSourceDirectory,
}

/// <summary>
/// Result of <see cref="OutputPathResolver.Resolve"/>: the usable directory, where it came from, and a
/// Chinese diagnostic when a configured path was refused and the source directory was used instead.
/// </summary>
public sealed record OutputDirectoryResolution(
    string Directory,
    OutputDirectorySource Source,
    string? Warning)
{
    public bool IsFallback => Source is OutputDirectorySource.FallbackSourceDirectory;
}

/// <summary>
/// The single output-directory rule shared by the four media pages. The "使用全局路径" switch selects
/// between the Settings page path and the page-local path; an empty choice always falls back to the
/// source file's folder, and an invalid path never throws: it reports why and falls back as well.
/// </summary>
public static class OutputPathResolver
{
    public static OutputDirectoryResolution Resolve(
        bool useGlobalOutputPath,
        string? globalOutputPath,
        string? localOutputPath,
        string? sourceDirectory)
    {
        var source = NormalizeSource(sourceDirectory, out var sourceWarning);
        var configured = useGlobalOutputPath ? globalOutputPath : localOutputPath;

        if (string.IsNullOrWhiteSpace(configured))
        {
            return sourceWarning is null
                ? new OutputDirectoryResolution(source, OutputDirectorySource.SourceDirectory, null)
                : new OutputDirectoryResolution(
                    source,
                    OutputDirectorySource.FallbackSourceDirectory,
                    sourceWarning);
        }

        if (TryNormalize(configured, out var normalized, out var reason))
        {
            return new OutputDirectoryResolution(
                normalized,
                useGlobalOutputPath ? OutputDirectorySource.Global : OutputDirectorySource.Local,
                null);
        }

        var label = useGlobalOutputPath ? "设置中的输出目录" : "参数栏中的输出目录";
        return new OutputDirectoryResolution(
            source,
            OutputDirectorySource.FallbackSourceDirectory,
            $"{label}无效（{configured.Trim()}）：{reason.TrimEnd('。')}；已回退到源文件目录。");
    }

    private static string NormalizeSource(string? sourceDirectory, out string? warning)
    {
        warning = null;
        if (string.IsNullOrWhiteSpace(sourceDirectory))
        {
            return Environment.CurrentDirectory;
        }

        // This is the parent of an imported path. Rechecking it for every preview
        // sends a redundant metadata request to the server for files on a share.
        if (TryNormalize(sourceDirectory, out var normalized, out var reason, checkForFile: false))
        {
            return normalized;
        }

        warning = $"无法解析源文件目录（{sourceDirectory.Trim()}）：{reason.TrimEnd('。')}；已回退到当前目录。";
        return Environment.CurrentDirectory;
    }

    private static bool TryNormalize(string path, out string normalized, out string reason, bool checkForFile = true)
    {
        normalized = string.Empty;
        reason = string.Empty;

        var candidate = path.Trim();
        if (candidate.Length == 0)
        {
            reason = "路径为空。";
            return false;
        }

        if (IsBareDrive(candidate))
        {
            reason = "只填写了盘符，请给出完整目录。";
            return false;
        }

        try
        {
            normalized = Path.GetFullPath(candidate);
        }
        catch (PathTooLongException)
        {
            reason = "路径过长，超过系统限制。";
            return false;
        }
        catch (SecurityException)
        {
            reason = "没有访问该路径的权限。";
            return false;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            reason = $"路径格式无效（{exception.Message}）。";
            return false;
        }
        catch (IOException exception)
        {
            reason = exception.Message;
            return false;
        }

        if (!ValidateSegments(normalized, out reason))
        {
            normalized = string.Empty;
            return false;
        }

        if (checkForFile && File.Exists(normalized))
        {
            reason = "该路径是一个文件，不能作为输出目录。";
            normalized = string.Empty;
            return false;
        }

        return true;
    }

    /// <summary>
    /// .NET Core dropped Windows illegal-character checks from <see cref="Path.GetFullPath(string)"/>,
    /// so "C:\bad|dir" would otherwise pass; validate each segment ourselves. The drive prefix ("C:")
    /// and the leading empty segments of a UNC path ("\\server\share") are expected and skipped.
    /// </summary>
    private static bool ValidateSegments(string fullPath, out string reason)
    {
        reason = string.Empty;
        var invalid = Path.GetInvalidFileNameChars();
        var segments = fullPath.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        for (var index = 0; index < segments.Length; index++)
        {
            var segment = segments[index];
            if (index == 0 && IsDriveSegment(segment))
            {
                continue;
            }

            if (segment.Length > 255)
            {
                reason = $"路径段“{segment}”超过 255 个字符。";
                return false;
            }

            foreach (var character in segment)
            {
                if (Array.IndexOf(invalid, character) >= 0)
                {
                    reason = char.IsControl(character)
                        ? $"路径段“{segment}”包含非法控制字符 U+{(int)character:X4}。"
                        : $"路径段“{segment}”包含非法字符“{character}”。";
                    return false;
                }
            }

            if (OperatingSystem.IsWindows() && (segment.EndsWith(' ') || segment.EndsWith('.')))
            {
                reason = $"路径段“{segment}”不能以空格或句点结尾。";
                return false;
            }
        }

        return true;
    }

    private static bool IsBareDrive(string candidate) =>
        candidate.Length == 2 && candidate[1] == ':' && char.IsAsciiLetter(candidate[0]);

    private static bool IsDriveSegment(string segment) =>
        segment.Length == 2 && segment[1] == ':' && char.IsAsciiLetter(segment[0]);
}
