using System.Text.Json;
using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Diagnostics;

/// <summary>What ffprobe wrote to stdout, judged independently of its exit code.</summary>
public enum FfprobeStdoutKind
{
    /// <summary>Nothing but whitespace: ffprobe could not describe the input at all.</summary>
    Empty,

    /// <summary>Text that is not one JSON object (a JSON array, a partial document, plain text).</summary>
    InvalidJson,

    /// <summary>One JSON object, possibly carrying an <c>error</c> member.</summary>
    JsonObject,
}

/// <summary>
/// The exit-code policy shared by the inspector and the media probe.
/// </summary>
/// <remarks>
/// <para>
/// ffprobe exits non-zero for files it can still describe: a truncated MP4 either lacks the moov atom
/// (empty stdout) or fails while reading packets after the header was already printed. The header still
/// contains a complete <c>format</c>/<c>streams</c> document, so the exit code alone must not discard it.
/// stdout is therefore judged on its own: a JSON object is used even when the process failed, and only
/// empty or non-JSON output is fatal.
/// </para>
/// <para>
/// The warning/document text is folded into the diagnostics list: the translated reason for a non-zero
/// exit, the cleaned offending line, and for a successful run the first stderr line (a fragmented MP4,
/// for example, exits 0 with <c>stream 0 ... partial file</c> on stderr).
/// </para>
/// </remarks>
public static class FfprobeOutputPolicy
{
    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>
    /// Classifies stdout with the same JSON tolerance as the parsers (<c>AllowTrailingCommas</c>, comments
    /// skipped, object root). The document is parsed once here for validation and once by the caller's
    /// parser; that cost is negligible next to running ffprobe.
    /// </summary>
    public static FfprobeStdoutKind ClassifyStdout(string? standardOutput)
    {
        if (string.IsNullOrWhiteSpace(standardOutput))
        {
            return FfprobeStdoutKind.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(standardOutput, JsonOptions);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? FfprobeStdoutKind.JsonObject
                : FfprobeStdoutKind.InvalidJson;
        }
        catch (JsonException)
        {
            return FfprobeStdoutKind.InvalidJson;
        }
    }

    /// <summary>
    /// Adds the process-level diagnostics to the ones the JSON document already carries (an
    /// <c>error.code</c>/<c>error.string</c> pair). Duplicates are dropped case-insensitively.
    /// </summary>
    public static IReadOnlyList<string> ComposeDiagnostics(
        IReadOnlyList<string> parsedDiagnostics,
        int exitCode,
        string? standardError)
    {
        ArgumentNullException.ThrowIfNull(parsedDiagnostics);

        var diagnostics = new List<string>(parsedDiagnostics);

        if (exitCode != 0)
        {
            var info = FfmpegErrorTranslator.Default.Translate(exitCode, standardError);
            Add(diagnostics, $"ffprobe 退出码 {exitCode}：{info.Title}");
            Add(diagnostics, info.RawTail);
        }
        else
        {
            Add(diagnostics, FirstLine(standardError));
        }

        return diagnostics;
    }

    private static void Add(List<string> diagnostics, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var candidate = value.Trim();
        foreach (var existing in diagnostics)
        {
            if (existing.Contains(candidate, StringComparison.OrdinalIgnoreCase)
                || candidate.Contains(existing, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        diagnostics.Add(candidate);
    }

    private static string FirstLine(string? text)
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
                return trimmed.Length <= 400 ? trimmed : trimmed[..400] + "…";
            }
        }

        return string.Empty;
    }
}
