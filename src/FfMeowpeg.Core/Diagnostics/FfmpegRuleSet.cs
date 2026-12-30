using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FfMeowpeg.Core.Diagnostics;

internal sealed class FfmpegRuleSet
{
    public FfmpegRuleSet(
        Regex componentRegex,
        FfmpegRule[] rules,
        string[] fatalLines,
        int rootCauseMaxLinesUp)
    {
        ComponentRegex = componentRegex;
        Rules = rules;
        FatalLines = fatalLines;
        RootCauseMaxLinesUp = rootCauseMaxLinesUp;
    }

    public Regex ComponentRegex { get; }

    public FfmpegRule[] Rules { get; }

    public string[] FatalLines { get; }

    public int RootCauseMaxLinesUp { get; }
}

internal sealed class FfmpegRule
{
    public FfmpegRule(
        int index,
        string id,
        string stage,
        string severity,
        int priority,
        FfmpegRuleMatch match,
        FfmpegRuleText text,
        Regex[] lineRegexes)
    {
        Index = index;
        Id = id;
        Stage = stage;
        Severity = severity;
        Priority = priority;
        Match = match;
        Text = text;
        LineRegexes = lineRegexes;
    }

    public int Index { get; }

    public string Id { get; }

    public string Stage { get; }

    public string Severity { get; }

    public int Priority { get; }

    public FfmpegRuleMatch Match { get; }

    public FfmpegRuleText Text { get; }

    public Regex[] LineRegexes { get; }
}

internal sealed class FfmpegRuleMatch
{
    public FfmpegRuleMatch(
        string[] line,
        string[] anyLine,
        string[] notLine,
        string[] module)
    {
        Line = line;
        AnyLine = anyLine;
        NotLine = notLine;
        Module = module;
    }

    public string[] Line { get; }

    public string[] AnyLine { get; }

    public string[] NotLine { get; }

    public string[] Module { get; }
}

internal sealed class FfmpegRuleText
{
    public FfmpegRuleText(string title, string detail, string[] fix)
    {
        Title = title;
        Detail = detail;
        Fix = fix;
    }

    public string Title { get; }

    public string Detail { get; }

    public string[] Fix { get; }
}

internal static class FfmpegRuleSetLoader
{
    private const string ResourceSuffix = "ffmpeg-stderr-rules.json";
    private const string DefaultComponentRegex =
        @"\[(?<module>[A-Za-z0-9_.\-]+) @ 0x[0-9a-fA-F]+\]";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static FfmpegRuleSet? LoadEmbedded()
    {
        try
        {
            var assembly = typeof(FfmpegRuleSetLoader).Assembly;
            var name = assembly.GetManifestResourceNames()
                .FirstOrDefault(candidate => candidate.EndsWith(ResourceSuffix, StringComparison.Ordinal));
            if (name is null)
            {
                return null;
            }

            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null)
            {
                return null;
            }

            using var reader = new StreamReader(stream);
            return Parse(reader.ReadToEnd());
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static FfmpegRuleSet? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var document = JsonSerializer.Deserialize<FfmpegRuleSetDocument>(json, Options);
            return Build(document);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static FfmpegRuleSet? Build(FfmpegRuleSetDocument? document)
    {
        if (document?.Rules is not { Count: > 0 } ruleDocuments)
        {
            return null;
        }

        var rules = new FfmpegRule[ruleDocuments.Count];
        for (var index = 0; index < ruleDocuments.Count; index++)
        {
            var rule = ruleDocuments[index];
            if (rule is null || rule.Match is null || rule.Zh is null)
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(rule.Id)
                || string.IsNullOrWhiteSpace(rule.Stage)
                || string.IsNullOrWhiteSpace(rule.Severity)
                || string.IsNullOrWhiteSpace(rule.Zh.Title)
                || string.IsNullOrWhiteSpace(rule.Zh.Detail)
                || rule.Zh.Fix is null)
            {
                return null;
            }

            var match = new FfmpegRuleMatch(
                Normalize(rule.Match.Line),
                Normalize(rule.Match.AnyLine),
                Normalize(rule.Match.NotLine),
                Normalize(rule.Match.Module));
            if (match.Line.Length == 0 && match.AnyLine.Length == 0 && rule.Match.LineRe is not { Length: > 0 })
            {
                return null;
            }

            Regex[] lineRegexes;
            try
            {
                lineRegexes = (rule.Match.LineRe ?? [])
                    .Where(pattern => !string.IsNullOrWhiteSpace(pattern))
                    .Select(CompileRegex)
                    .ToArray();
            }
            catch (ArgumentException)
            {
                return null;
            }

            var fixes = rule.Zh.Fix
                .Where(fix => !string.IsNullOrWhiteSpace(fix))
                .ToArray();
            if (fixes.Length == 0)
            {
                return null;
            }

            rules[index] = new FfmpegRule(
                index,
                rule.Id.Trim(),
                rule.Stage.Trim(),
                rule.Severity.Trim(),
                rule.Priority,
                match,
                new FfmpegRuleText(rule.Zh.Title.Trim(), rule.Zh.Detail.Trim(), fixes),
                lineRegexes);
        }

        Regex componentRegex;
        try
        {
            componentRegex = CompileRegex(document.Meta?.ComponentRegex ?? DefaultComponentRegex);
        }
        catch (ArgumentException)
        {
            return null;
        }

        var fatalLines = document.Meta?.RootCause?.FatalLines is { Length: > 0 } configured
            ? Normalize(configured)
            : new[] { "conversion failed!" };
        var maxLinesUp = document.Meta?.RootCause?.MaxLinesUp ?? 40;
        if (maxLinesUp <= 0)
        {
            maxLinesUp = 40;
        }

        return new FfmpegRuleSet(componentRegex, rules, fatalLines, maxLinesUp);
    }

    /// <summary>The rule library uses Python named groups; .NET spells the same construct <c>(?&lt;name&gt;...)</c>.</summary>
    private static Regex CompileRegex(string pattern) =>
        new(
            pattern.Replace("(?P<", "(?<", StringComparison.Ordinal),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string[] Normalize(string[]? values) =>
        values is null
            ? []
            : values
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .ToArray();

    private sealed class FfmpegRuleSetDocument
    {
        [JsonPropertyName("meta")]
        public FfmpegMetaDocument? Meta { get; set; }

        [JsonPropertyName("rules")]
        public List<FfmpegRuleDocument?>? Rules { get; set; }
    }

    private sealed class FfmpegMetaDocument
    {
        [JsonPropertyName("component_regex")]
        public string? ComponentRegex { get; set; }

        [JsonPropertyName("root_cause")]
        public FfmpegRootCauseDocument? RootCause { get; set; }
    }

    private sealed class FfmpegRootCauseDocument
    {
        [JsonPropertyName("fatal_lines")]
        public string[]? FatalLines { get; set; }

        [JsonPropertyName("max_lines_up")]
        public int? MaxLinesUp { get; set; }
    }

    private sealed class FfmpegRuleDocument
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("stage")]
        public string? Stage { get; set; }

        [JsonPropertyName("severity")]
        public string? Severity { get; set; }

        [JsonPropertyName("priority")]
        public int Priority { get; set; }

        [JsonPropertyName("match")]
        public FfmpegMatchDocument? Match { get; set; }

        [JsonPropertyName("zh")]
        public FfmpegZhDocument? Zh { get; set; }
    }

    private sealed class FfmpegMatchDocument
    {
        [JsonPropertyName("line")]
        public string[]? Line { get; set; }

        [JsonPropertyName("any_line")]
        public string[]? AnyLine { get; set; }

        [JsonPropertyName("line_re")]
        public string[]? LineRe { get; set; }

        [JsonPropertyName("not_line")]
        public string[]? NotLine { get; set; }

        [JsonPropertyName("module")]
        public string[]? Module { get; set; }
    }

    private sealed class FfmpegZhDocument
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("detail")]
        public string? Detail { get; set; }

        [JsonPropertyName("fix")]
        public string[]? Fix { get; set; }
    }
}
