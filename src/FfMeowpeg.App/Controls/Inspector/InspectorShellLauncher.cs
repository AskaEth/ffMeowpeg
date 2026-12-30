using System.ComponentModel;
using System.Diagnostics;

namespace FfMeowpeg.App.Controls.Inspector;

/// <summary>
/// Starts a file with its default app or reveals it in Explorer. Every failure is swallowed and turned
/// into a Chinese reason so a row button can never throw; the page shows that reason in its InfoBar.
/// </summary>
public static class InspectorShellLauncher
{
    /// <summary>True when <paramref name="path"/> still names a file on disk.</summary>
    public static bool FileExists(string? path) =>
        !string.IsNullOrWhiteSpace(path) && File.Exists(path);

    /// <summary>Opens the file with the shell's default association; returns <c>null</c> on success.</summary>
    public static string? OpenWithDefaultApp(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return "文件不存在，可能已被移动或删除。";
        }

        try
        {
            Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true,
            });
            return null;
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            return $"没有可用于打开该文件的默认应用（{exception.Message}）";
        }
    }

    /// <summary>
    /// Reveals the file in Explorer with <c>/select,</c>; a missing file or a rejected selection falls
    /// back to opening the parent folder. Returns <c>null</c> on success.
    /// </summary>
    public static string? OpenContainingFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "文件路径为空。";
        }

        string? directory;
        try
        {
            directory = Path.GetDirectoryName(path);
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            return $"无法确定文件所在目录（{exception.Message}）";
        }

        if (string.IsNullOrEmpty(directory))
        {
            return "无法确定文件所在目录。";
        }

        if (File.Exists(path))
        {
            try
            {
                StartExplorer($"/select,{Quote(path)}");
                return null;
            }
            catch (Exception exception) when (IsRecoverable(exception))
            {
                // Explorer rejected the /select form; fall back to the parent folder below.
            }
        }

        if (!Directory.Exists(directory))
        {
            return "文件所在目录不存在，可能已被移动或删除。";
        }

        return OpenDirectory(directory);
    }

    private static string? OpenDirectory(string directory)
    {
        try
        {
            Process.Start(new ProcessStartInfo(directory)
            {
                UseShellExecute = true,
            });
            return null;
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            return $"无法打开文件所在位置（{exception.Message}）";
        }
    }

    private static void StartExplorer(string arguments) =>
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = arguments,
            UseShellExecute = true,
        });

    private static string Quote(string path) => $"\"{path}\"";

    private static bool IsRecoverable(Exception exception) => exception is
        IOException
        or UnauthorizedAccessException
        or Win32Exception
        or InvalidOperationException
        or ArgumentException
        or NotSupportedException;
}
