using System.Globalization;
using System.Security;
using System.Text;

namespace FfMeowpeg.Core.Jobs;

/// <summary>
/// Writes the complete stdout/stderr of a failed ffmpeg or ffprobe run to one UTF-8 file and prunes old
/// files.
/// </summary>
/// <remarks>
/// <para>
/// Writing never throws: a job must still be reported as failed when the log directory is read-only or
/// the disk is full. <see cref="TryWrite"/> returns <c>null</c> in that case and the caller falls back to
/// the translated error message without a log path.
/// </para>
/// <para>
/// A log is first written to a uniquely named <c>.tmp</c> file and then moved into place without
/// overwrite, so a reader never observes a half-written <c>.log</c> and two simultaneous failures cannot
/// share a file name. The file name carries an optional caller prefix, a timestamp and the short job id;
/// the input name is cleaned because it may contain characters that are illegal in a file name.
/// </para>
/// <para>
/// Retention runs after each successful write, newest first: files older than <see cref="JobLogOptions.MaxAge"/>
/// are deleted, then the surplus beyond <see cref="JobLogOptions.MaxFiles"/> is deleted oldest-first. The
/// file that was just written is never deleted. Cleanup failures are ignored.
/// </para>
/// </remarks>
public sealed class JobLogSink
{
    private const string LogExtension = ".log";
    private const string TemporaryExtension = ".tmp";
    private const int InputSlugLength = 32;
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly string TruncatedMarker =
        Environment.NewLine + "[truncated] 日志超过大小上限，后续输出已丢弃。" + Environment.NewLine;

    private readonly JobLogOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly object _cleanupGate = new();

    public JobLogSink(JobLogOptions? options = null, TimeProvider? timeProvider = null)
    {
        _options = options ?? new JobLogOptions();
        _options.Validate();
        _timeProvider = timeProvider ?? TimeProvider.System;
        LocalAppDataRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    }

    public JobLogOptions Options => _options;

    public string Directory => _options.Directory;

    /// <summary>Root used to shorten the log path for the progress message; may be empty.</summary>
    public string LocalAppDataRoot { get; }

    /// <summary>
    /// Writes one log and prunes old logs. Returns <c>null</c> when the file could not be written; the
    /// caller must continue handling the failure.
    /// </summary>
    /// <param name="context">Run details written as the log body.</param>
    /// <param name="fileNamePrefix">
    /// Optional literal placed before the timestamp, e.g. <c>probe-</c>. Characters that are illegal in a
    /// file name are dropped; a prefix that ends up empty is ignored.
    /// </param>
    /// <param name="state">
    /// Value of the <c>state:</c> header. Defaults to <c>failed</c>; probe runs that produced usable output
    /// with diagnostics pass their own label.
    /// </param>
    /// <param name="executableLabel">
    /// Label of the <c>executable:</c> header line. Defaults to <c>ffmpeg</c> so the job-log format stays
    /// unchanged; probe logs pass <c>ffprobe</c>.
    /// </param>
    public JobLogWriteResult? TryWrite(
        JobLogContext context,
        string? fileNamePrefix = null,
        string? state = null,
        string executableLabel = "ffmpeg")
    {
        ArgumentNullException.ThrowIfNull(context);
        state = string.IsNullOrWhiteSpace(state) ? "failed" : state.Trim();
        executableLabel = string.IsNullOrWhiteSpace(executableLabel) ? "ffmpeg" : executableLabel.Trim();

        string? temporaryPath = null;
        try
        {
            System.IO.Directory.CreateDirectory(_options.Directory);
            var content = BuildContent(context, state, executableLabel, out var truncated);
            var bytes = Utf8NoBom.GetBytes(content);

            temporaryPath = Path.Combine(
                _options.Directory,
                $".{Guid.NewGuid():N}{TemporaryExtension}");
            using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.SequentialScan))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            var targetPath = ReserveTargetPath(context, fileNamePrefix);
            while (true)
            {
                try
                {
                    File.Move(temporaryPath, targetPath);
                    break;
                }
                catch (IOException) when (File.Exists(targetPath))
                {
                    // Another writer reserved the name between the check and the move; pick the next suffix.
                    targetPath = ReserveTargetPath(context, fileNamePrefix);
                }
            }

            temporaryPath = null;

            Cleanup(targetPath);
            return new JobLogWriteResult(targetPath, truncated);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or SecurityException
            or NotSupportedException
            or ArgumentException
            or PathTooLongException)
        {
            return null;
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    /// <summary>
    /// Deletes expired logs, then the oldest surplus logs. Safe to call at startup; never throws.
    /// </summary>
    public void Cleanup() => Cleanup(keepPath: null);

    private void Cleanup(string? keepPath)
    {
        lock (_cleanupGate)
        {
            try
            {
                var directory = new DirectoryInfo(_options.Directory);
                if (!directory.Exists)
                {
                    return;
                }

                var files = directory
                    .GetFiles("*" + LogExtension, SearchOption.TopDirectoryOnly)
                    .OrderByDescending(file => file.LastWriteTimeUtc)
                    .ThenByDescending(file => file.Name, StringComparer.Ordinal)
                    .ToList();

                // Pass 1: anything older than the retention window goes, whatever the file count is.
                var cutoff = _timeProvider.GetUtcNow().UtcDateTime - _options.MaxAge;
                var survivors = new List<FileInfo>(files.Count);
                foreach (var file in files)
                {
                    if (IsKeepFile(file, keepPath) || file.LastWriteTimeUtc >= cutoff)
                    {
                        survivors.Add(file);
                    }
                    else
                    {
                        TryDelete(file.FullName);
                    }
                }

                // Pass 2: the survivors are still newest-first, so drop everything past the file cap.
                for (var index = _options.MaxFiles; index < survivors.Count; index++)
                {
                    if (!IsKeepFile(survivors[index], keepPath))
                    {
                        TryDelete(survivors[index].FullName);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or SecurityException
                or NotSupportedException)
            {
                // Cleanup is best-effort; a stale file must never fail a job.
            }
        }
    }

    private static bool IsKeepFile(FileInfo file, string? keepPath) =>
        keepPath is not null
        && string.Equals(file.FullName, keepPath, PathComparison);

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or SecurityException
            or NotSupportedException)
        {
        }
    }

    private string ReserveTargetPath(JobLogContext context, string? fileNamePrefix)
    {
        var stem = Path.Combine(
            _options.Directory,
            $"{NormalizePrefix(fileNamePrefix)}"
            + $"{context.FinishedAt.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}"
            + $"-{ShortJobId(context.JobId)}"
            + $"-{InputSlug(context.InputPath)}");

        var candidate = stem + LogExtension;
        for (var suffix = 2; File.Exists(candidate); suffix++)
        {
            candidate = $"{stem}-{suffix}{LogExtension}";
        }

        return candidate;
    }

    /// <summary>Keeps a caller-supplied prefix usable as a file name; anything unsafe becomes a no-op.</summary>
    private static string NormalizePrefix(string? prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(prefix.Length);
        foreach (var character in prefix.Trim())
        {
            if (char.IsControl(character)
                || character == Path.DirectorySeparatorChar
                || character == Path.AltDirectorySeparatorChar
                || IsInvalidFileNameCharacter(character))
            {
                continue;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    private string BuildContent(JobLogContext context, string state, string executableLabel, out bool truncated)
    {
        var builder = new StringBuilder();
        var markerBytes = Utf8NoBom.GetByteCount(TruncatedMarker);
        var remaining = Math.Max(0, _options.MaxBytes - markerBytes);
        var cut = false;

        void Append(string? text)
        {
            if (cut || string.IsNullOrEmpty(text))
            {
                return;
            }

            var bytes = Utf8NoBom.GetByteCount(text);
            if (bytes <= remaining)
            {
                builder.Append(text);
                remaining -= bytes;
                return;
            }

            var length = FittingPrefixLength(text, remaining);
            if (length > 0)
            {
                builder.Append(text, 0, length);
                remaining -= Utf8NoBom.GetByteCount(text.AsSpan(0, length));
            }

            cut = true;
        }

        AppendLine("ffMeowpeg job log");
        AppendLine($"job id: {context.JobId}");
        AppendLine($"state: {state}");
        AppendLine($"exit code: {context.ExitCode.ToString(CultureInfo.InvariantCulture)}");
        AppendLine($"started: {FormatTimestamp(context.StartedAt)}");
        AppendLine($"finished: {FormatTimestamp(context.FinishedAt)}");
        AppendLine($"duration: {FormatDuration(context.FinishedAt - context.StartedAt)}");
        AppendLine($"{executableLabel}: {context.Executable}");
        AppendLine($"working directory: {context.WorkingDirectory ?? System.IO.Directory.GetCurrentDirectory()}");
        AppendLine($"input: {context.InputPath}");
        AppendLine($"output: {context.OutputPath ?? "(none)"}");
        AppendLine($"argv ({context.Arguments.Count.ToString(CultureInfo.InvariantCulture)}):");
        for (var index = 0; index < context.Arguments.Count; index++)
        {
            AppendLine($"  [{index.ToString(CultureInfo.InvariantCulture)}] {QuoteArgument(context.Arguments[index])}");
        }

        if (!string.IsNullOrEmpty(context.Note))
        {
            AppendLine($"note: {context.Note}");
        }

        AppendLine(string.Empty);
        AppendLine($"stdout ({context.StandardOutput?.Length ?? 0} chars):");
        Append(EnsureTrailingNewline(context.StandardOutput));
        AppendLine(string.Empty);
        AppendLine($"stderr ({context.StandardError?.Length ?? 0} chars):");
        Append(EnsureTrailingNewline(context.StandardError));

        if (cut)
        {
            builder.Append(TruncatedMarker);
        }

        truncated = cut;
        return builder.ToString();

        void AppendLine(string line)
        {
            Append(line);
            Append(Environment.NewLine);
        }
    }

    private static int FittingPrefixLength(string text, long byteBudget)
    {
        if (byteBudget <= 0)
        {
            return 0;
        }

        var low = 0;
        var high = text.Length;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (Utf8NoBom.GetByteCount(text.AsSpan(0, middle)) <= byteBudget)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        // Do not split a surrogate pair: the second half would become U+FFFD.
        if (low > 0 && low < text.Length && char.IsHighSurrogate(text[low - 1]))
        {
            low--;
        }

        return low;
    }

    private static string EnsureTrailingNewline(string? text) =>
        string.IsNullOrEmpty(text)
            ? "<empty>" + Environment.NewLine
            : text.EndsWith('\n') ? text : text + Environment.NewLine;

    private static string ShortJobId(Guid jobId) => jobId.ToString("N")[..8];

    private static string InputSlug(string inputPath)
    {
        var name = Path.GetFileNameWithoutExtension(inputPath);
        if (string.IsNullOrWhiteSpace(name))
        {
            return "job";
        }

        var builder = new StringBuilder(name.Length);
        foreach (var character in name)
        {
            if (builder.Length >= InputSlugLength)
            {
                break;
            }

            builder.Append(char.IsControl(character) || IsInvalidFileNameCharacter(character) ? '_' : character);
        }

        var slug = builder.ToString().Trim(' ', '.', '_');
        return slug.Length == 0 ? "job" : slug;
    }

    private static bool IsInvalidFileNameCharacter(char character)
    {
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            if (character == invalid)
            {
                return true;
            }
        }

        return false;
    }

    private static string QuoteArgument(string argument) =>
        argument.Length > 0 && argument.AsSpan().IndexOfAny(' ', '\t', '"') < 0
            ? argument
            : "\"" + argument.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static string FormatTimestamp(DateTimeOffset value) =>
        value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
        {
            return "unknown";
        }

        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}.{duration.Milliseconds:000}"
            : $"{duration.Minutes:00}:{duration.Seconds:00}.{duration.Milliseconds:000}";
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
