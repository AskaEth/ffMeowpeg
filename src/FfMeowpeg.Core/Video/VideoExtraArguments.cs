using System.Text;

namespace FfMeowpeg.Core.Video;

/// <summary>
/// Splits free-form extra argv text without a shell. Whitespace separates tokens; single and double quotes
/// group text; a backslash escapes the next quote, backslash or whitespace character.
/// </summary>
/// <remarks>
/// The queue owns the input/output paths, overwrite flag, stdin handling and the progress protocol. A lone
/// <c>-</c> (ffmpeg's stdout output target) and <c>--</c> (the end-of-options marker) are rejected outright,
/// and a bare token is accepted only when the option before it is a known value-taking option. Together
/// those rules prevent an extra token from silently becoming a second output path.
/// </remarks>
public static class VideoExtraArguments
{
    private static readonly string[] ForbiddenOptions =
    [
        "-i",
        "-y",
        "-progress",
        "-nostdin",
    ];

    /// <summary>
    /// Options that consume the next token as their value. Bare values are accepted only after one of these
    /// separated options; every other token must follow a known value-taking option, so a stray token can
    /// never silently become a second output path.
    /// </summary>
    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal)
    {
        "-avoid_negative_ts",
        "-bits_per_raw_sample",
        "-chroma_sample_location",
        "-codec",
        "-codec:a",
        "-codec:s",
        "-codec:v",
        "-enc_time_base",
        "-field_order",
        "-filter_complex_script",
        "-filter_script",
        "-filter_script:a",
        "-filter_script:v",
        "-filter_threads",
        "-filter_complex_threads",
        "-frames:a",
        "-frames:s",
        "-frames:v",
        "-max_error_rate",
        "-max_muxing_queue_size",
        "-muxdelay",
        "-muxpreload",
        "-q:a",
        "-q:v",
        "-qscale",
        "-qscale:a",
        "-qscale:v",
        "-rc_init_occupancy",
        "-sseof",
        "-thread_type",
        "-timestamp",
        "-video_track_timescale",
        "-vsync",
        "-acodec",
        "-vcodec",
        "-scodec",
        "-async",
        "-itsoffset",
        "-aspect",
        "-aq-mode",
        "-aq-strength",
        "-bf",
        "-b:a",
        "-b:v",
        "-bufsize",
        "-c",
        "-c:a",
        "-c:s",
        "-c:v",
        "-coder",
        "-color_primaries",
        "-color_range",
        "-color_trc",
        "-colorspace",
        "-cpu-used",
        "-crf",
        "-crf-max",
        "-cq",
        "-deblock",
        "-disposition",
        "-disposition:a",
        "-disposition:s",
        "-disposition:v",
        "-enforce_hrd",
        "-extbrc",
        "-f",
        "-filler_data",
        "-filter:a",
        "-filter:v",
        "-filter_complex",
        "-flags",
        "-flags2",
        "-fps_mode",
        "-g",
        "-global_quality",
        "-init_qpB",
        "-init_qpI",
        "-init_qpP",
        "-keyint_min",
        "-la_depth",
        "-lag-in-frames",
        "-level",
        "-loglevel",
        "-look_ahead",
        "-look_ahead_depth",
        "-map",
        "-map_chapters",
        "-map_metadata",
        "-maxrate",
        "-me_method",
        "-metadata",
        "-min-keyint",
        "-minrate",
        "-movflags",
        "-multipass",
        "-pa_lookahead_buffer_depth",
        "-pass",
        "-passlogfile",
        "-pix_fmt",
        "-preanalysis",
        "-preset",
        "-profile",
        "-profile:v",
        "-psy-rd",
        "-qp_b",
        "-qp_i",
        "-qp_p",
        "-quality",
        "-r",
        "-rc",
        "-rc-lookahead",
        "-refs",
        "-row-mt",
        "-s",
        "-sc_threshold",
        "-scenario",
        "-spatial-aq",
        "-ss",
        "-stats_period",
        "-subq",
        "-surfaces",
        "-svtav1-params",
        "-t",
        "-tag:a",
        "-tag:s",
        "-tag:v",
        "-temporal-aq",
        "-threads",
        "-timecode",
        "-to",
        "-trellis",
        "-tune",
        "-usage",
        "-vbaq",
        "-vendor",
        "-vf",
        "-af",
        "-write_tmcd",
        "-x264-params",
        "-x264opts",
        "-x265-log-level",
        "-x265-params",
        "-zerolatency",
    };

    private static readonly string[] ValueOptionPrefixes =
    [
        "-b:",
        "-c:",
        "-disposition:",
        "-filter:",
        "-init_qp",
        "-metadata:",
        "-qp_",
        "-tag:",
        "-x264",
        "-x265-",
    ];

    /// <summary>Tokenizes and validates extra output arguments.</summary>
    /// <exception cref="VideoConfigurationException">The text is malformed or contains a forbidden token.</exception>
    public static IReadOnlyList<string> Parse(
        string? text,
        string? inputPath = null,
        string? outputPath = null)
    {
        var tokens = Tokenize(text);
        Validate(tokens, inputPath, outputPath);
        return tokens;
    }

    /// <summary>Splits the text into argv tokens, honouring quotes and escapes.</summary>
    /// <exception cref="VideoConfigurationException">A quote is not closed.</exception>
    public static IReadOnlyList<string> Tokenize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var tokens = new List<string>();
        var current = new StringBuilder();
        var inToken = false;
        var quote = '\0';
        var quoteStart = -1;

        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];

            if (quote != '\0')
            {
                if (character == quote)
                {
                    quote = '\0';
                    continue;
                }

                if (quote == '"' && character == '\\' && index + 1 < text.Length
                    && text[index + 1] is '"' or '\\')
                {
                    current.Append(text[++index]);
                    continue;
                }

                current.Append(character);
                continue;
            }

            if (char.IsWhiteSpace(character))
            {
                if (inToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    inToken = false;
                }

                continue;
            }

            if (character is '"' or '\'')
            {
                quote = character;
                quoteStart = index;
                inToken = true;
                continue;
            }

            if (character == '\\' && index + 1 < text.Length)
            {
                var next = text[index + 1];
                if (next is '"' or '\'' or '\\' || char.IsWhiteSpace(next))
                {
                    current.Append(next);
                    inToken = true;
                    index++;
                    continue;
                }
            }

            current.Append(character);
            inToken = true;
        }

        if (quote != '\0')
        {
            throw new VideoConfigurationException(
                $"额外 argv 中的 {quote} 引号未闭合（从第 {quoteStart + 1} 个字符开始）。");
        }

        if (inToken)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    /// <summary>Whether a token takes over an option the job model owns.</summary>
    internal static bool IsForbiddenOption(string token) =>
        ForbiddenOptions.Any(option =>
            token.Equals(option, StringComparison.Ordinal)
            || token.StartsWith(option + "=", StringComparison.Ordinal));

    private static bool ConsumesValue(string token)
    {
        if (!token.StartsWith('-') || token.Contains('='))
        {
            return false;
        }

        if (ValueOptions.Contains(token))
        {
            return true;
        }

        return ValueOptionPrefixes.Any(prefix => token.StartsWith(prefix, StringComparison.Ordinal));
    }

    private static void Validate(
        IReadOnlyList<string> tokens,
        string? inputPath,
        string? outputPath)
    {
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];

            if (token == "--")
            {
                // ffmpeg treats -- as end-of-options: every following token becomes a positional output
                // argument, so this marker must never appear in the extra tail.
                throw new VideoConfigurationException(
                    "额外 argv 不能使用“--”：ffmpeg 会结束选项解析并把其后的参数当成输出路径，输出路径由任务模型独占管理。");
            }

            if (token == "-")
            {
                // A lone dash is ffmpeg's stdout output target, not an option. It would become output #1
                // and take -map/-c:v/-tag:v away from the real output path inserted by the queue.
                throw new VideoConfigurationException(
                    "额外 argv 不能使用单独的“-”：ffmpeg 会把它当成输出路径（stdout），输出路径由任务模型独占管理。");
            }

            if (IsForbiddenOption(token))
            {
                throw new VideoConfigurationException(
                    $"额外 argv 不能包含 {token}：输入、输出、进度和标准输入由任务模型独占管理，请删除该参数。");
            }

            if (MatchesPath(token, inputPath) || MatchesPath(token, outputPath))
            {
                throw new VideoConfigurationException(
                    $"额外 argv 不能指定输入或输出路径（“{token}”）：路径由任务模型生成。");
            }

            if (!token.StartsWith('-') && (index == 0 || !ConsumesValue(tokens[index - 1])))
            {
                throw new VideoConfigurationException(
                    $"额外 argv 第 {index + 1} 项“{token}”是裸参数，但没有被允许取值的选项消费；"
                    + "ffmpeg 会把裸参数当成输出路径。请删除该裸参数，或改用高级栏的结构化字段。");
            }
        }
    }

    private static bool MatchesPath(string token, string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && token.Equals(path, StringComparison.OrdinalIgnoreCase);
}
