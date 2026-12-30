namespace FfMeowpeg.Core.Diagnostics;

/// <summary>
/// The per-file text the video page shows when a probe failed: the generic sentence plus the concrete
/// reason (translated ffprobe failure and log path) collected in <c>ProbeSummary</c>.
/// </summary>
public static class ProbeFailureText
{
    public const string DefaultReason = "媒体信息探测失败，无法生成命令。";

    /// <summary>e.g. <c>clip.mp4：找不到输入文件：…；完整日志：%LOCALAPPDATA%\…</c>.</summary>
    public static string DescribeFile(string fileName, string? detail)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        return $"{fileName}：{Reason(detail)}";
    }

    /// <summary>Two-line command-preview text: the generic sentence, then the concrete reason.</summary>
    public static string DescribePreview(string? detail) =>
        $"媒体探测失败，无法生成预览。{Environment.NewLine}{Reason(detail)}";

    /// <summary>
    /// Composes a probe failure as <c>标题：建议（原始输出：…）；原因；完整日志：…</c>. The reason (e.g.
    /// "stdout is not one JSON object") must precede the log path so the actionable part stays visible when
    /// the path is shortened.
    /// </summary>
    public static string ComposeFailure(
        int exitCode,
        string? standardError,
        string reason,
        string? logPath,
        string? localAppDataRoot)
    {
        var info = FfmpegErrorTranslator.Default.Translate(exitCode, standardError);
        var message = $"{info.ToMessage()}；{Reason(reason)}";
        return FfmpegFailureMessage.AppendLogPath(message, logPath, localAppDataRoot);
    }

    private static string Reason(string? detail) =>
        string.IsNullOrWhiteSpace(detail) ? DefaultReason : detail.Trim();
}
