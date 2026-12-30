namespace FfMeowpeg.Core.Diagnostics;

/// <summary>
/// Human-readable translation of an ffmpeg failure.
/// </summary>
/// <param name="Title">Short cause, suitable as a headline in the job list.</param>
/// <param name="Explanation">Why ffmpeg failed, in plain language.</param>
/// <param name="Suggestion">What the user can do next.</param>
/// <param name="RawTail">The stderr line that caused the match, shortened for the progress message.</param>
public sealed record FfmpegErrorInfo(
    string Title,
    string Explanation,
    string Suggestion,
    string RawTail)
{
    /// <summary>
    /// Formats the translated failure as a single <c>JobProgress.Message</c>: title, suggestion and the
    /// shortened raw line for diagnostics.
    /// </summary>
    public string ToMessage()
    {
        var message = $"{Title}：{Suggestion}";
        return RawTail.Length == 0 ? message : $"{message}（原始输出：{RawTail}）";
    }
}
