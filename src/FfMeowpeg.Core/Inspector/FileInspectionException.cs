namespace FfMeowpeg.Core.Inspector;

/// <summary>
/// Raised when ffprobe cannot inspect a file. Keeps the full stderr plus the raw JSON (when ffprobe
/// managed to emit one) so the page can show a diagnosable reason instead of an empty row, and the path of
/// the full <c>probe-</c> log when one was written.
/// </summary>
public sealed class FileInspectionException : Exception
{
    private const int FirstLineCharacterLimit = 400;

    public FileInspectionException(
        string message,
        string standardError,
        string? jsonOutput = null,
        Exception? innerException = null,
        string? logPath = null)
        : base(message, innerException)
    {
        StandardError = standardError ?? string.Empty;
        JsonOutput = string.IsNullOrWhiteSpace(jsonOutput) ? null : jsonOutput;
        LogPath = string.IsNullOrWhiteSpace(logPath) ? null : logPath;
    }

    public string StandardError { get; }

    public string? JsonOutput { get; }

    /// <summary>Full <c>probe-</c> log written for this failure, or <c>null</c> when logging failed.</summary>
    public string? LogPath { get; }

    public string StandardErrorFirstLine => FirstLine(StandardError);

    public static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                return trimmed.Length <= FirstLineCharacterLimit
                    ? trimmed
                    : trimmed[..FirstLineCharacterLimit] + "…";
            }
        }

        return string.Empty;
    }
}
