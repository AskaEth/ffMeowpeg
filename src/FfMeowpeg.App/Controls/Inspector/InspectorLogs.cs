using System.Diagnostics;
using FfMeowpeg.Core.Jobs;

namespace FfMeowpeg.App.Controls.Inspector;

/// <summary>
/// Opens the probe/job log directory or one <c>probe-</c> log with the shell. A missing directory is created
/// first; every failure (no shell, permissions, deleted file) is swallowed so a log button can never take
/// down the page.
/// </summary>
public static class InspectorLogs
{
    /// <summary><c>%LOCALAPPDATA%\YeiJ\ffMeowpeg\logs\jobs</c>, the directory the shared sink writes to.</summary>
    public static string Directory => JobLogOptions.DefaultDirectory;

    public static void OpenDirectory()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            return;
        }

        Open(Directory);
    }

    public static void OpenFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            OpenDirectory();
            return;
        }

        try
        {
            if (!File.Exists(path))
            {
                OpenDirectory();
                return;
            }

            Open(path);
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
        }
    }

    private static void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true,
            });
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
        }
    }

    private static bool IsRecoverable(Exception exception) => exception is
        IOException
        or UnauthorizedAccessException
        or System.ComponentModel.Win32Exception
        or InvalidOperationException
        or ArgumentException
        or NotSupportedException;
}
