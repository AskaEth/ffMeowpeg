namespace FfMeowpeg.Core.Jobs;

/// <summary>
/// Where and how failed-job logs are kept. The default directory is under the user's local application
/// data, never the application directory: an installed copy lives in Program Files, which is read-only
/// for a normal user, and the working directory is no better because it depends on how the app was started.
/// </summary>
public sealed record JobLogOptions
{
    public const int DefaultMaxFiles = 50;

    public const long DefaultMaxBytes = 8L * 1024 * 1024;

    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromDays(14);

    /// <summary>Directory holding one UTF-8 log file per failed ffmpeg invocation.</summary>
    public string Directory { get; init; } = DefaultDirectory;

    /// <summary>Newest files kept regardless of age; older surplus files are deleted after each write.</summary>
    public int MaxFiles { get; init; } = DefaultMaxFiles;

    /// <summary>Files older than this are deleted after each write, even when the file count is below the cap.</summary>
    public TimeSpan MaxAge { get; init; } = DefaultMaxAge;

    /// <summary>Hard size cap for one log file; output beyond it is dropped and marked as truncated.</summary>
    public long MaxBytes { get; init; } = DefaultMaxBytes;

    /// <summary>
    /// <c>%LOCALAPPDATA%\YeiJ\ffMeowpeg\logs\jobs\</c> on Windows. The path is resolved per user, so the
    /// portable and the installed build share the same writable location.
    /// </summary>
    public static string DefaultDirectory
    {
        get
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                // A stripped-down environment may report no local app data; the temp directory is still
                // user-writable and keeps the sink out of the application directory.
                localAppData = Path.GetTempPath();
            }

            return Path.Combine(localAppData, "YeiJ", "ffMeowpeg", "logs", "jobs");
        }
    }

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Directory))
        {
            throw new ArgumentException("Job log directory must not be empty.", nameof(Directory));
        }

        if (MaxFiles < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxFiles), MaxFiles, "MaxFiles must be at least 1.");
        }

        if (MaxAge <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxAge), MaxAge, "MaxAge must be positive.");
        }

        if (MaxBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxBytes), MaxBytes, "MaxBytes must be positive.");
        }
    }
}

/// <summary>Everything a failure log records about one ffmpeg run.</summary>
public sealed record JobLogContext
{
    public required Guid JobId { get; init; }

    public required string InputPath { get; init; }

    public string? OutputPath { get; init; }

    public required string Executable { get; init; }

    public required IReadOnlyList<string> Arguments { get; init; }

    /// <summary>Working directory passed to the process, or <c>null</c> when it inherited the app's.</summary>
    public string? WorkingDirectory { get; init; }

    public required int ExitCode { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required DateTimeOffset FinishedAt { get; init; }

    public string? StandardOutput { get; init; }

    public string? StandardError { get; init; }

    /// <summary>A non-process failure detail, such as an exception that prevented ffmpeg from starting.</summary>
    public string? Note { get; init; }
}

/// <summary>Path of a written log file and whether its payload hit the size cap.</summary>
public sealed record JobLogWriteResult(string Path, bool Truncated);
