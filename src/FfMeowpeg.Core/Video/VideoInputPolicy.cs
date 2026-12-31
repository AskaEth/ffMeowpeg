namespace FfMeowpeg.Core.Video;

/// <summary>
/// Explicit selections always reach ffprobe. During recursive imports, avoid launching a
/// process for each common sidecar, still, document or audio track next to the footage.
/// Unfamiliar extensions (and files without one) are candidates in both cases.
/// </summary>
public static class VideoInputPolicy
{
    private static readonly HashSet<string> FolderExclusions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".vtt", ".webvtt", ".sub", ".idx", ".lrc",
        ".jpg", ".jpeg", ".bmp", ".png", ".tif", ".tiff", ".svg", ".ico", ".dng",
        ".cr2", ".cr3", ".nef", ".arw", ".xmp", ".thm", ".cpi", ".clpi",
        ".mp3", ".flac", ".aac", ".wav", ".wma", ".aiff", ".opus", ".m4a",
        ".txt", ".nfo", ".md", ".log", ".csv", ".pdf", ".json", ".xml", ".ini",
        ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".html", ".css", ".js",
        ".dll", ".exe", ".lnk", ".url", ".db", ".zip", ".7z", ".rar", ".tmp",
    };

    public static bool ShouldProbe(string path, bool fromFolder) =>
        !string.IsNullOrWhiteSpace(path) && (!fromFolder || !FolderExclusions.Contains(Path.GetExtension(path)));
}
