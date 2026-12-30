using System.Text.RegularExpressions;

namespace FfMeowpeg.Core.Diagnostics;

/// <summary>
/// Turns ffmpeg stderr into a short Chinese title, explanation and actionable suggestion using the
/// embedded rule library in <c>ffmpeg-stderr-rules.json</c>.
/// </summary>
/// <remarks>
/// <para>
/// Rules are matched against the whole stderr text. <c>line</c> patterns are OR-ed on a single line,
/// <c>any_line</c> patterns are OR-ed across the whole text, and when both are present both conditions
/// must hold (they may come from different lines). <c>line_re</c> captures named groups into the
/// <c>{name}</c> placeholders of the Chinese copy. <c>not_line</c> vetoes the matched line and
/// <c>module</c> requires the <c>[name @ 0x...]</c> tag on that line.
/// </para>
/// <para>
/// Selection is severity-aware. When a configured fatal line (default <c>conversion failed!</c>) is
/// present, the nearest <c>severity=error</c> hit at or above it within
/// <c>root_cause.max_lines_up</c> wins, then the lowest-priority error anywhere, and only then the
/// fallback rule. Without a fatal line errors beat warnings; warnings are used only when no error
/// matched. A fallback/unknown result takes its <c>RawTail</c> from the last non-fatal, non-empty
/// line instead of the trailing <c>Conversion failed!</c>.
/// </para>
/// <para>
/// The embedded resource is loaded lazily and never throws: a missing or corrupt rule file degrades to
/// the generic message so a broken translation table cannot break the job queue, and a failed load is
/// retried by the next translator instance instead of being cached forever.
/// </para>
/// </remarks>
public sealed class FfmpegErrorTranslator
{
    private const int RawTailLimit = 240;

    private static readonly object EmbeddedRuleSetGate = new();
    private static FfmpegRuleSet? _embeddedRuleSet;

    private readonly FfmpegRuleSet? _ruleSet;

    public FfmpegErrorTranslator()
        => _ruleSet = GetEmbeddedRuleSet();

    /// <summary>Test hook: builds a translator from rule JSON instead of the embedded resource.</summary>
    internal FfmpegErrorTranslator(string? ruleJson)
        => _ruleSet = FfmpegRuleSetLoader.Parse(ruleJson);

    public static FfmpegErrorTranslator Default { get; } = new();

    internal int RuleCount => _ruleSet?.Rules.Length ?? 0;

    internal IReadOnlyList<string> RuleIds =>
        _ruleSet?.Rules.Select(rule => rule.Id).ToArray() ?? Array.Empty<string>();

    private static FfmpegRuleSet? GetEmbeddedRuleSet()
    {
        lock (EmbeddedRuleSetGate)
        {
            // A null result is not cached: a transient load failure may be retried by the next call.
            _embeddedRuleSet ??= FfmpegRuleSetLoader.LoadEmbedded();
            return _embeddedRuleSet;
        }
    }

    /// <summary>Translates an ffmpeg failure described by its exit code and stderr text.</summary>
    public FfmpegErrorInfo Translate(int exitCode, string? standardError)
        => TranslateDetailed(exitCode, standardError).Info;

    internal FfmpegErrorTranslation TranslateDetailed(int exitCode, string? standardError)
    {
        var text = standardError ?? string.Empty;
        var lines = SplitLines(text);
        var ruleSet = _ruleSet;
        if (ruleSet is not null && lines.Length > 0)
        {
            var hits = new List<RuleHit>();
            foreach (var rule in ruleSet.Rules)
            {
                if (TryMatch(rule, lines, ruleSet.ComponentRegex, out var hit))
                {
                    hits.Add(hit);
                }
            }

            if (hits.Count > 0)
            {
                var errors = hits
                    .Where(hit => !IsFallback(hit.Rule) && IsSeverity(hit.Rule, "error"))
                    .OrderBy(hit => hit.Rule.Priority)
                    .ThenBy(hit => hit.Rule.Index)
                    .ToList();
                var warnings = hits
                    .Where(hit => !IsFallback(hit.Rule) && IsSeverity(hit.Rule, "warning"))
                    .OrderBy(hit => hit.Rule.Priority)
                    .ThenBy(hit => hit.Rule.Index)
                    .ToList();
                var fallback = hits
                    .Where(hit => IsFallback(hit.Rule))
                    .OrderBy(hit => hit.Rule.Priority)
                    .ThenBy(hit => hit.Rule.Index)
                    .FirstOrDefault();

                var fatalIndex = FindLastFatalLineIndex(lines, ruleSet.FatalLines);
                if (fatalIndex >= 0)
                {
                    var rootCause = FindRootCause(errors, fatalIndex, ruleSet.RootCauseMaxLinesUp);
                    if (rootCause is not null)
                    {
                        return new FfmpegErrorTranslation(rootCause.Rule.Id, CreateInfo(rootCause));
                    }

                    if (errors.Count > 0)
                    {
                        return new FfmpegErrorTranslation(errors[0].Rule.Id, CreateInfo(errors[0]));
                    }

                    var rawTail = FindFallbackRawTail(lines, ruleSet.FatalLines, ruleSet.RootCauseMaxLinesUp);
                    return fallback is not null
                        ? new FfmpegErrorTranslation(fallback.Rule.Id, CreateInfo(fallback, rawTail))
                        : new FfmpegErrorTranslation(null, CreateGenericFallback(exitCode, rawTail));
                }

                if (errors.Count > 0)
                {
                    return new FfmpegErrorTranslation(errors[0].Rule.Id, CreateInfo(errors[0]));
                }

                if (warnings.Count > 0)
                {
                    return new FfmpegErrorTranslation(warnings[0].Rule.Id, CreateInfo(warnings[0]));
                }

                if (fallback is not null)
                {
                    return new FfmpegErrorTranslation(
                        fallback.Rule.Id,
                        CreateInfo(
                            fallback,
                            FindFallbackRawTail(lines, ruleSet.FatalLines, ruleSet.RootCauseMaxLinesUp)));
                }
            }
        }

        var genericRawTail = ruleSet is null
            ? LastLine(lines)
            : FindFallbackRawTail(lines, ruleSet.FatalLines, ruleSet.RootCauseMaxLinesUp);
        return new FfmpegErrorTranslation(null, CreateGenericFallback(exitCode, genericRawTail));
    }

    private static bool IsFallback(FfmpegRule rule) =>
        string.Equals(rule.Stage, "fallback", StringComparison.OrdinalIgnoreCase);

    private static bool IsSeverity(FfmpegRule rule, string severity) =>
        string.Equals(rule.Severity, severity, StringComparison.OrdinalIgnoreCase);

    private static int FindLastFatalLineIndex(IReadOnlyList<string> lines, IReadOnlyList<string> fatalLines)
    {
        for (var index = lines.Count - 1; index >= 0; index--)
        {
            if (ContainsAny(lines[index], fatalLines))
            {
                return index;
            }
        }

        return -1;
    }

    private static string FindFallbackRawTail(
        IReadOnlyList<string> lines,
        IReadOnlyList<string> fatalLines,
        int maxLinesUp)
    {
        var start = lines.Count - 1;
        var end = Math.Max(0, start - maxLinesUp);
        for (var index = start; index >= end; index--)
        {
            if (ContainsAny(lines[index], fatalLines))
            {
                continue;
            }

            var cleaned = CleanLine(lines[index]);
            if (cleaned.Length > 0)
            {
                return Truncate(cleaned);
            }
        }

        return LastLine(lines);
    }

    private static string LastLine(IReadOnlyList<string> lines) =>
        lines.Count > 0 ? Truncate(CleanLine(lines[^1])) : string.Empty;

    private static bool TryMatch(
        FfmpegRule rule,
        string[] lines,
        Regex componentRegex,
        out RuleHit hit)
    {
        hit = default!;
        var hitIndex = -1;
        Match? lineMatch = null;
        Regex? matchedRegex = null;

        if (rule.Match.Line.Length > 0)
        {
            for (var index = lines.Length - 1; index >= 0; index--)
            {
                if (ContainsAny(lines[index], rule.Match.Line)
                    && !ContainsAny(lines[index], rule.Match.NotLine))
                {
                    hitIndex = index;
                    break;
                }
            }

            if (hitIndex < 0)
            {
                return false;
            }
        }

        if (rule.LineRegexes.Length > 0)
        {
            for (var index = lines.Length - 1; index >= 0; index--)
            {
                if (ContainsAny(lines[index], rule.Match.NotLine))
                {
                    continue;
                }

                foreach (var regex in rule.LineRegexes)
                {
                    var match = regex.Match(lines[index]);
                    if (match.Success)
                    {
                        hitIndex = index;
                        lineMatch = match;
                        matchedRegex = regex;
                        break;
                    }
                }

                if (lineMatch is not null)
                {
                    break;
                }
            }

            if (lineMatch is null)
            {
                return false;
            }
        }

        if (rule.Match.AnyLine.Length > 0)
        {
            var anyIndex = -1;
            for (var index = lines.Length - 1; index >= 0; index--)
            {
                if (ContainsAny(lines[index], rule.Match.AnyLine))
                {
                    anyIndex = index;
                    break;
                }
            }

            if (anyIndex < 0)
            {
                return false;
            }

            if (hitIndex < 0)
            {
                hitIndex = anyIndex;
            }
        }

        if (hitIndex < 0 || ContainsAny(lines[hitIndex], rule.Match.NotLine))
        {
            return false;
        }

        if (rule.Match.Module.Length > 0)
        {
            var module = ExtractModule(lines[hitIndex], componentRegex);
            if (module is null
                || !rule.Match.Module.Contains(module, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        if (lineMatch is not null && matchedRegex is not null)
        {
            foreach (var name in matchedRegex.GetGroupNames())
            {
                if (int.TryParse(name, out _))
                {
                    continue;
                }

                var value = lineMatch.Groups[name].Value;
                if (value.Length > 0)
                {
                    variables[name] = value;
                }
            }
        }

        hit = new RuleHit(rule, hitIndex, lines[hitIndex], variables);
        return true;
    }

    private static RuleHit? FindRootCause(
        IReadOnlyList<RuleHit> errorHits,
        int fatalIndex,
        int maxLinesUp)
    {
        var end = Math.Max(0, fatalIndex - maxLinesUp);
        for (var index = fatalIndex; index >= end; index--)
        {
            foreach (var hit in errorHits)
            {
                if (hit.HitLineIndex == index)
                {
                    return hit;
                }
            }
        }

        return null;
    }

    private static FfmpegErrorInfo CreateInfo(RuleHit hit) =>
        CreateInfo(hit, Truncate(CleanLine(hit.HitLine)));

    private static FfmpegErrorInfo CreateInfo(RuleHit hit, string rawTail)
    {
        var title = ReplacePlaceholders(hit.Rule.Text.Title, hit.Variables);
        var explanation = ReplacePlaceholders(hit.Rule.Text.Detail, hit.Variables);
        var fixes = hit.Rule.Text.Fix
            .Select(fix => ReplacePlaceholders(fix, hit.Variables))
            .Where(fix => fix.Length > 0)
            .ToArray();
        var suggestion = fixes.Length > 0 ? string.Join("；", fixes) : explanation;
        return new FfmpegErrorInfo(title, explanation, suggestion, rawTail);
    }

    private static string ReplacePlaceholders(string template, IReadOnlyDictionary<string, string> variables) =>
        Regex.Replace(
            template,
            @"\{([A-Za-z0-9_]+)\}",
            match => variables.TryGetValue(match.Groups[1].Value, out var value) ? value : string.Empty);

    private static bool ContainsAny(string line, IReadOnlyList<string> patterns)
    {
        for (var index = 0; index < patterns.Count; index++)
        {
            if (line.Contains(patterns[index], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ExtractModule(string line, Regex componentRegex)
    {
        var match = componentRegex.Match(line);
        return match.Success ? match.Groups["module"].Value : null;
    }

    private static string[] SplitLines(string text) =>
        text.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();

    private static FfmpegErrorInfo CreateGenericFallback(int exitCode, string rawTail)
    {
        var title = exitCode == 0 ? "任务失败" : $"任务失败（ffmpeg 退出码 {exitCode}）";
        return new FfmpegErrorInfo(
            title,
            "ffmpeg 未能完成本次任务，可能由参数、输入文件或运行环境问题导致。",
            "请查看完整日志确认输入文件可读、参数正确后重试；若问题持续，请把日志反馈给开发者。",
            rawTail);
    }

    /// <summary>Drops ffmpeg's <c>[h264_nvenc @ 0x0000...]</c> prefix so the raw line reads as a sentence.</summary>
    private static string CleanLine(string line)
    {
        var trimmed = line.Trim();
        if (!trimmed.StartsWith('['))
        {
            return trimmed;
        }

        var closing = trimmed.IndexOf(']');
        return closing > 0 && trimmed[..closing].Contains('@')
            ? trimmed[(closing + 1)..].Trim()
            : trimmed;
    }

    private static string Truncate(string text) =>
        text.Length <= RawTailLimit ? text : text[..RawTailLimit] + "…";

    private sealed record RuleHit(
        FfmpegRule Rule,
        int HitLineIndex,
        string HitLine,
        IReadOnlyDictionary<string, string> Variables);
}

internal sealed record FfmpegErrorTranslation(string? RuleId, FfmpegErrorInfo Info);
