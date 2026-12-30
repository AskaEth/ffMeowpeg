namespace FfMeowpeg.Core.Diagnostics;

/// <summary>
/// Builds the user-facing failure text from a translation and an optional full-log path.
/// </summary>
/// <remarks>
/// The progress message is a fixed-width part of the UI, so a full log path must never push it past a
/// readable size. The path is first shown relative to <c>%LOCALAPPDATA%</c>, then reduced to an ellipsis
/// plus the file name, and only as a last resort is the rest of the message shortened.
/// </remarks>
public static class FfmpegFailureMessage
{
    public const int DefaultMaxLength = 600;

    private const string LogLabel = "；完整日志：";

    /// <summary>Title, suggestion and shortened raw line, followed by the full-log path when one exists.</summary>
    public static string Compose(
        int exitCode,
        string? standardError,
        string? logPath,
        string? localAppDataRoot = null,
        int maxLength = DefaultMaxLength) =>
        Compose(FfmpegErrorTranslator.Default.Translate(exitCode, standardError), logPath, localAppDataRoot, maxLength);

    /// <inheritdoc cref="Compose(int, string?, string?, string?, int)"/>
    public static string Compose(
        FfmpegErrorInfo info,
        string? logPath,
        string? localAppDataRoot = null,
        int maxLength = DefaultMaxLength)
    {
        ArgumentNullException.ThrowIfNull(info);
        var message = info.ToMessage();
        return AppendLogPath(message, logPath, localAppDataRoot, maxLength);
    }

    /// <summary>
    /// Body for a dialog that already shows <see cref="FfmpegErrorInfo.Title"/> as its headline: the
    /// suggestion plus the log path. Falls back to the raw-line form when no log could be written.
    /// </summary>
    public static string ComposeSuggestion(
        FfmpegErrorInfo info,
        string? logPath,
        string? localAppDataRoot = null,
        int maxLength = DefaultMaxLength)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (string.IsNullOrEmpty(logPath))
        {
            return Clip(info.ToMessage(), maxLength);
        }

        var body = string.IsNullOrWhiteSpace(info.Suggestion) ? info.Explanation : info.Suggestion;
        return AppendLogPath(body, logPath, localAppDataRoot, maxLength);
    }

    /// <summary>Appends the log path to an arbitrary failure message, shortening the path when needed.</summary>
    public static string AppendLogPath(
        string message,
        string? logPath,
        string? localAppDataRoot = null,
        int maxLength = DefaultMaxLength)
    {
        message ??= string.Empty;
        if (maxLength <= 0)
        {
            return string.Empty;
        }

        if (string.IsNullOrEmpty(logPath))
        {
            return Clip(message, maxLength);
        }

        var pathBudget = Math.Max(16, maxLength - LogLabel.Length - message.Length);
        pathBudget = Math.Min(pathBudget, Math.Max(16, maxLength / 2));
        var suffix = LogLabel + ShortenPath(logPath, localAppDataRoot, pathBudget);
        if (message.Length + suffix.Length <= maxLength)
        {
            return message + suffix;
        }

        return Clip(message, Math.Max(1, maxLength - suffix.Length)) + suffix;
    }

    /// <summary>Title for a dialog, degrading to <paramref name="fallback"/> when the rule table is empty.</summary>
    public static string TitleOf(FfmpegErrorInfo info, string fallback)
    {
        ArgumentNullException.ThrowIfNull(info);
        return string.IsNullOrWhiteSpace(info.Title) ? fallback : info.Title;
    }

    /// <summary>
    /// Shortens a log path for display: <c>%LOCALAPPDATA%</c>-relative first, then an ellipsis plus the
    /// file name, then a clipped file name.
    /// </summary>
    public static string ShortenPath(string path, string? localAppDataRoot, int maxLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (maxLength <= 0)
        {
            return string.Empty;
        }

        var display = path;
        if (!string.IsNullOrWhiteSpace(localAppDataRoot))
        {
            var root = Path.TrimEndingDirectorySeparator(localAppDataRoot);
            if (display.StartsWith(root, PathComparison) && display.Length > root.Length)
            {
                display = "%LOCALAPPDATA%" + display[root.Length..];
            }
        }

        if (display.Length <= maxLength)
        {
            return display;
        }

        var fileName = Path.GetFileName(path);
        var dotted = "…" + Path.DirectorySeparatorChar + fileName;
        if (dotted.Length <= maxLength)
        {
            return dotted;
        }

        return Clip(fileName, maxLength);
    }

    private static string Clip(string text, int maxLength)
    {
        if (maxLength <= 0)
        {
            return string.Empty;
        }

        return text.Length <= maxLength ? text : text[..(maxLength - 1)] + "…";
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
