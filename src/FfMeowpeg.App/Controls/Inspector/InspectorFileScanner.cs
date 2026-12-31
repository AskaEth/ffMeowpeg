using System.Security;
using FileAttributes = System.IO.FileAttributes;

namespace FfMeowpeg.App.Controls.Inspector;

/// <summary>
/// Recursive folder scan for the inspector. It skips reparse points, tolerates inaccessible
/// directories and caps the result so a giant tree cannot flood the page.
/// </summary>
internal static class InspectorFileScanner
{
    public const int FileLimit = 2000;

    private const int ProgressInterval = 250;

    public static FolderScanResult Scan(
        IReadOnlyList<string> roots,
        IReadOnlySet<string> acceptedExtensions,
        Action<int, int>? onProgress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(acceptedExtensions);

        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        var scannedFiles = 0;
        var skippedFiles = 0;
        var skippedDirectories = 0;
        var limitReached = false;

        for (var index = roots.Count - 1; index >= 0; index--)
        {
            pending.Push(roots[index]);
        }

        while (pending.Count > 0 && !limitReached)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();

            try
            {
                // Windows directory enumeration already returns attributes. Reuse them so a
                // network share need not answer another metadata request for each entry.
                foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    FileAttributes attributes;
                    try
                    {
                        attributes = entry.Attributes;
                    }
                    catch (Exception exception) when (IsAccessFailure(exception))
                    {
                        continue;
                    }

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        if ((attributes & FileAttributes.ReparsePoint) == 0)
                        {
                            pending.Push(entry.FullName);
                        }

                        continue;
                    }

                    scannedFiles++;
                    if (scannedFiles % ProgressInterval == 0)
                    {
                        onProgress?.Invoke(scannedFiles, files.Count);
                    }

                    if (!IsAccepted(entry.Name, acceptedExtensions))
                    {
                        skippedFiles++;
                        continue;
                    }

                    if (files.Count >= FileLimit)
                    {
                        limitReached = true;
                        break;
                    }

                    if (seen.Add(entry.FullName))
                    {
                        files.Add(entry.FullName);
                    }
                }
            }
            catch (Exception exception) when (IsAccessFailure(exception))
            {
                skippedDirectories++;
            }
        }

        onProgress?.Invoke(scannedFiles, files.Count);
        return new FolderScanResult(files, scannedFiles, skippedFiles, skippedDirectories, limitReached);
    }

    public static bool IsAccepted(string path, IReadOnlySet<string> acceptedExtensions)
    {
        var extension = Path.GetExtension(path);
        return extension.Length > 1 && acceptedExtensions.Contains(extension[1..]);
    }

    private static bool IsAccessFailure(Exception exception) =>
        exception is UnauthorizedAccessException or IOException or SecurityException;
}

internal sealed record FolderScanResult(
    IReadOnlyList<string> Files,
    int ScannedFiles,
    int SkippedUnsupported,
    int SkippedDirectories,
    bool LimitReached);
