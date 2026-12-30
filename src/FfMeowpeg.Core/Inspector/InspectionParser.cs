using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Inspector;

/// <summary>
/// Parses <c>ffprobe -print_format json -show_format -show_streams -show_chapters -show_programs
/// -show_error</c> output into <see cref="FileInspection"/>. Unknown or partial documents are
/// accepted; only malformed JSON is rejected.
/// </summary>
public static class InspectionParser
{
    /// <summary>A still image normally lasts at most one frame at 25 fps (~40 ms).</summary>
    private static readonly TimeSpan StillImageDurationLimit = TimeSpan.FromMilliseconds(100);

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".tif", ".tiff", ".gif",
    };

    /// <summary>
    /// Demuxer/codec names that only exist for animation, so the container itself is proof even when
    /// ffprobe reports no frame count or duration. Animated APNG and animated WebP are emitted exactly like
    /// that: <c>format_name=apng</c>/<c>codec_name=apng</c> and <c>format_name=webp_anim</c>, with no
    /// <c>nb_frames</c> and no stream/format duration.
    /// </summary>
    private static readonly HashSet<string> AnimatedImageFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "apng", "webp_anim",
    };

    private static readonly Regex PixelDepthPattern = new(
        @"(?<depth>\d{2})(?:le|be|msb|lsb)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> EightBitPixelFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "yuv420p", "yuv422p", "yuv444p",
        "yuvj420p", "yuvj422p", "yuvj444p",
        "yuva420p", "yuva422p", "yuva444p",
        "nv12", "nv21", "nv16", "nv24", "nv42",
        "gray", "ya8", "pal8", "monob", "monow",
        "rgb24", "bgr24", "rgba", "bgra", "argb", "abgr",
        "rgb0", "bgr0", "0rgb", "0bgr",
        "rgb565le", "rgb565be", "rgb555le", "rgb555be",
    };

    public static FileInspection Parse(
        string json,
        string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("ffprobe produced no JSON output.", nameof(json));
        }

        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });

        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("ffprobe JSON root must be an object.");
        }

        var formatName = FormatName(root);
        var streams = ReadStreams(root, formatName, path, ReadFormatDuration(root));
        var chapters = ReadChapters(root);
        var programs = ReadPrograms(root);
        var format = ReadFormat(root, path, streams, programs);
        var diagnostics = ReadDiagnostics(root);

        return new FileInspection(
            path,
            json,
            format,
            streams,
            chapters,
            programs,
            diagnostics);
    }

    private static InspectionFormat ReadFormat(
        JsonElement root,
        string path,
        IReadOnlyList<InspectionStream> streams,
        IReadOnlyList<InspectionProgram> programs)
    {
        string? formatName = null;
        string? formatLongName = null;
        TimeSpan? startTime = null;
        TimeSpan? duration = null;
        long? sizeBytes = null;
        long? bitRate = null;
        int? probeScore = null;
        int? declaredStreamCount = null;
        int? declaredProgramCount = null;
        IReadOnlyDictionary<string, string>? tags = null;

        if (root.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.Object)
        {
            formatName = GetString(format, "format_name");
            formatLongName = GetString(format, "format_long_name");
            startTime = ParseDuration(GetString(format, "start_time"));
            duration = ParseDuration(GetString(format, "duration"));
            sizeBytes = ParseLong(GetString(format, "size"));
            bitRate = ParseLong(GetString(format, "bit_rate"));
            probeScore = GetInt32(format, "probe_score");
            declaredStreamCount = GetInt32(format, "nb_streams");
            declaredProgramCount = GetInt32(format, "nb_programs");
            tags = ReadTags(format);
        }

        duration ??= LongestStreamDuration(streams);
        sizeBytes ??= TryGetFileSize(path);

        return new InspectionFormat(
            formatName,
            formatLongName,
            startTime,
            duration,
            sizeBytes,
            bitRate,
            probeScore,
            declaredStreamCount ?? streams.Count,
            declaredProgramCount ?? programs.Count,
            tags);
    }

    private static IReadOnlyList<InspectionStream> ReadStreams(
        JsonElement root,
        string? formatName,
        string path,
        TimeSpan? formatDuration)
    {
        if (!root.TryGetProperty("streams", out var streamsElement)
            || streamsElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var streams = new List<InspectionStream>();
        foreach (var stream in streamsElement.EnumerateArray())
        {
            if (stream.ValueKind == JsonValueKind.Object)
            {
                streams.Add(ParseStream(stream, formatName, path, formatDuration));
            }
        }

        return streams;
    }

    private static InspectionStream ParseStream(
        JsonElement stream,
        string? formatName,
        string path,
        TimeSpan? formatDuration)
    {
        var tags = ReadTags(stream);
        var pixelFormat = GetString(stream, "pix_fmt");
        var sampleFormat = GetString(stream, "sample_fmt");
        var codecTag = GetString(stream, "codec_tag_string");
        var sideData = ReadSideData(stream);
        var colorTransfer = NullIfUnknown(GetString(stream, "color_transfer"));
        var colorPrimaries = NullIfUnknown(GetString(stream, "color_primaries"));
        var hdrFormat = ResolveHdrFormat(colorTransfer, colorPrimaries, codecTag, sideData);
        var duration = ParseDuration(GetString(stream, "duration"));

        return new InspectionStream(
            Index: GetInt32(stream, "index") ?? 0,
            Kind: MapKind(
                GetString(stream, "codec_type"),
                stream,
                formatName,
                path,
                duration ?? formatDuration),
            CodecName: GetString(stream, "codec_name") ?? "unknown",
            CodecLongName: GetString(stream, "codec_long_name"),
            Profile: GetString(stream, "profile"),
            Level: PositiveOrNull(GetInt32(stream, "level")),
            Width: GetInt32(stream, "width"),
            Height: GetInt32(stream, "height"),
            FrameRate: ParseFrameRate(GetString(stream, "avg_frame_rate"))
                ?? ParseFrameRate(GetString(stream, "r_frame_rate")),
            PixelFormat: pixelFormat,
            BitDepth: ResolveBitDepth(stream, pixelFormat, sampleFormat),
            ColorRange: NullIfUnknown(GetString(stream, "color_range")),
            ColorSpace: NullIfUnknown(GetString(stream, "color_space")),
            ColorTransfer: colorTransfer,
            ColorPrimaries: colorPrimaries,
            HdrFormat: hdrFormat,
            IsHdr: hdrFormat is not null,
            SampleFormat: sampleFormat,
            SampleRate: GetInt32(stream, "sample_rate"),
            Channels: GetInt32(stream, "channels"),
            ChannelLayout: GetString(stream, "channel_layout"),
            BitRate: ParseLong(GetString(stream, "bit_rate")),
            Duration: duration,
            Language: tags is not null && tags.TryGetValue("language", out var language) ? language : null,
            Rotation: ReadRotation(tags, sideData),
            DispositionFlags: ReadDispositionFlags(stream),
            SideData: sideData,
            Tags: tags);
    }

    private static IReadOnlyList<InspectionChapter> ReadChapters(JsonElement root)
    {
        if (!root.TryGetProperty("chapters", out var chaptersElement)
            || chaptersElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var chapters = new List<InspectionChapter>();
        var fallbackId = 0;
        foreach (var chapter in chaptersElement.EnumerateArray())
        {
            if (chapter.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var tags = ReadTags(chapter);
            chapters.Add(new InspectionChapter(
                Id: GetInt32(chapter, "id") ?? fallbackId,
                Start: ParseDuration(GetString(chapter, "start_time")),
                End: ParseDuration(GetString(chapter, "end_time")),
                Title: tags is not null && tags.TryGetValue("title", out var title) ? title : null,
                Tags: tags));
            fallbackId++;
        }

        return chapters;
    }

    private static IReadOnlyList<InspectionProgram> ReadPrograms(JsonElement root)
    {
        if (!root.TryGetProperty("programs", out var programsElement)
            || programsElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var programs = new List<InspectionProgram>();
        foreach (var program in programsElement.EnumerateArray())
        {
            if (program.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var indexes = new List<int>();
            if (program.TryGetProperty("streams", out var streams)
                && streams.ValueKind == JsonValueKind.Array)
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    if (stream.ValueKind == JsonValueKind.Object
                        && GetInt32(stream, "index") is { } index)
                    {
                        indexes.Add(index);
                    }
                }
            }

            var tags = ReadTags(program);
            programs.Add(new InspectionProgram(
                ProgramId: GetInt32(program, "program_id") ?? 0,
                ProgramNumber: GetInt32(program, "program_num") ?? 0,
                Name: tags is not null && tags.TryGetValue("title", out var title) ? title : null,
                StreamIndexes: indexes,
                Tags: tags));
        }

        return programs;
    }

    private static IReadOnlyList<string> ReadDiagnostics(JsonElement root)
    {
        if (!root.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var code = GetInt32(error, "code");
        var text = GetString(error, "string") ?? "unknown ffprobe error";
        return [code is null ? text : $"ffprobe error {code}: {text}"];
    }

    private static string? FormatName(JsonElement root) =>
        root.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.Object
            ? GetString(format, "format_name")
            : null;

    private static TimeSpan? ReadFormatDuration(JsonElement root) =>
        root.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.Object
            ? ParseDuration(GetString(format, "duration"))
            : null;

    /// <summary>
    /// Classifies one ffprobe stream. ffprobe reports every still image as a one-frame video stream, so
    /// the kind is decided by the input, not only by the container name:
    /// <list type="number">
    /// <item>cover art (<c>attached_pic=1</c>) is always an image;</item>
    /// <item>a stream whose demuxer or codec is animation-only (<c>apng</c>, <c>webp_anim</c>) is a video —
    /// ffprobe emits those without <c>nb_frames</c> or duration, so the container itself is the evidence;
    /// an animated GIF keeps <c>nb_frames &gt; 1</c> or a duration longer than one frame;</item>
    /// <item>a video stream is an image when the input looks like an image file — the demuxer is an image
    /// demuxer (<c>image2</c>, <c>*_pipe</c>) or the extension is one of
    /// <c>.png .jpg .jpeg .webp .bmp .tif .tiff .gif</c> — <b>and</b> holds at most one frame
    /// (<c>nb_frames</c> missing or ≤ 1) with no real duration (missing or ≤ 100 ms);</item>
    /// <item>everything else stays a video.</item>
    /// </list>
    /// A renamed video also keeps its many frames, so the extension alone cannot turn it into an image.
    /// ffmpeg writes a single-frame APNG as plain PNG (<c>png_pipe</c>/<c>png</c>), which still takes the
    /// still-image branch; a hand-crafted one-frame APNG keeps the <c>apng</c> container and is treated as
    /// animation because ffprobe gives no frame count to prove otherwise.
    /// </summary>
    private static MediaStreamKind MapKind(
        string? codecType,
        JsonElement stream,
        string? formatName,
        string path,
        TimeSpan? duration)
    {
        if (GetInt32(stream, "disposition", "attached_pic") == 1)
        {
            return MediaStreamKind.Image;
        }

        if (codecType == "video" && IsStillFrameImage(stream, formatName, path, duration))
        {
            return MediaStreamKind.Image;
        }

        return codecType switch
        {
            "video" => MediaStreamKind.Video,
            "audio" => MediaStreamKind.Audio,
            "subtitle" => MediaStreamKind.Subtitle,
            "attachment" => MediaStreamKind.Attachment,
            "data" => MediaStreamKind.Data,
            _ => MediaStreamKind.Unknown,
        };
    }

    private static bool IsStillFrameImage(
        JsonElement stream,
        string? formatName,
        string path,
        TimeSpan? duration)
    {
        if (IsAnimatedImageFormat(formatName)
            || IsAnimatedImageFormat(GetString(stream, "codec_name")))
        {
            return false;
        }

        if (!IsImageContainer(formatName) && !HasImageExtension(path))
        {
            return false;
        }

        var frames = GetInt32(stream, "nb_frames");
        if (frames is > 1)
        {
            return false;
        }

        return duration is null || duration <= StillImageDurationLimit;
    }

    private static bool IsAnimatedImageFormat(string? name) =>
        name is not null && AnimatedImageFormats.Contains(name);

    private static bool IsImageContainer(string? formatName) =>
        formatName is not null
        && (formatName.Contains("image2", StringComparison.OrdinalIgnoreCase)
            || formatName.Contains("_pipe", StringComparison.OrdinalIgnoreCase));

    private static bool HasImageExtension(string path)
    {
        try
        {
            return ImageExtensions.Contains(Path.GetExtension(path));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static int? ResolveBitDepth(JsonElement stream, string? pixelFormat, string? sampleFormat)
    {
        foreach (var property in new[] { "bits_per_raw_sample", "bits_per_sample" })
        {
            if (GetInt32(stream, property) is { } bits && bits > 0)
            {
                return bits;
            }
        }

        return DeriveBitDepth(pixelFormat, sampleFormat);
    }

    private static int? DeriveBitDepth(string? pixelFormat, string? sampleFormat)
    {
        if (!string.IsNullOrWhiteSpace(pixelFormat))
        {
            if (EightBitPixelFormats.Contains(pixelFormat))
            {
                return 8;
            }

            var match = PixelDepthPattern.Match(pixelFormat);
            if (match.Success
                && int.TryParse(match.Groups["depth"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var depth))
            {
                return depth switch
                {
                    9 or 10 or 12 or 14 or 16 => depth,
                    24 or 30 or 36 or 48 => depth / 3,
                    _ => null,
                };
            }

            return null;
        }

        return sampleFormat?.ToLowerInvariant() switch
        {
            "u8" or "u8p" => 8,
            "s16" or "s16p" => 16,
            "s32" or "s32p" or "flt" or "fltp" => 32,
            "s64" or "s64p" or "dbl" or "dblp" => 64,
            _ => null,
        };
    }

    private static string? ResolveHdrFormat(
        string? colorTransfer,
        string? colorPrimaries,
        string? codecTag,
        IReadOnlyList<InspectionSideData>? sideData)
    {
        if (sideData is not null
            && sideData.Any(item => item.Type.Contains("DOVI", StringComparison.OrdinalIgnoreCase)
                || item.Type.Contains("Dolby Vision", StringComparison.OrdinalIgnoreCase)))
        {
            return "Dolby Vision";
        }

        if (codecTag is not null
            && (codecTag.StartsWith("dvh", StringComparison.OrdinalIgnoreCase)
                || codecTag.StartsWith("dav1", StringComparison.OrdinalIgnoreCase)))
        {
            return "Dolby Vision";
        }

        return colorTransfer?.ToLowerInvariant() switch
        {
            "smpte2084" => "HDR10 (PQ)",
            "arib-std-b67" => "HLG",
            "smpte428" or "smpte431" or "smpte432" => "HDR (WCG)",
            "bt2020-10" or "bt2020-12" when IsBt2020(colorPrimaries) => "HDR (BT.2020)",
            "linear" when IsBt2020(colorPrimaries) => "HDR (BT.2020)",
            _ => HasHdrSideData(sideData) && IsBt2020(colorPrimaries) ? "HDR (BT.2020)" : null,
        };
    }

    private static bool IsBt2020(string? colorPrimaries) =>
        string.Equals(colorPrimaries, "bt2020", StringComparison.OrdinalIgnoreCase);

    private static bool HasHdrSideData(IReadOnlyList<InspectionSideData>? sideData) =>
        sideData?.Any(item => item.Type.Contains("Mastering display", StringComparison.OrdinalIgnoreCase)
            || item.Type.Contains("Content light level", StringComparison.OrdinalIgnoreCase)) == true;

    private static int? ReadRotation(
        IReadOnlyDictionary<string, string>? tags,
        IReadOnlyList<InspectionSideData>? sideData)
    {
        if (tags is not null
            && tags.TryGetValue("rotate", out var rotateTag)
            && int.TryParse(rotateTag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tagged))
        {
            return tagged;
        }

        if (sideData is null)
        {
            return null;
        }

        foreach (var item in sideData)
        {
            if (item.Properties.TryGetValue("rotation", out var rotation)
                && double.TryParse(rotation, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                return (int)Math.Round(parsed, MidpointRounding.AwayFromZero);
            }
        }

        return null;
    }

    private static IReadOnlyList<string>? ReadDispositionFlags(JsonElement stream)
    {
        if (!stream.TryGetProperty("disposition", out var disposition)
            || disposition.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var flags = new List<string>();
        foreach (var property in disposition.EnumerateObject())
        {
            if (GetInt32(disposition, property.Name) is { } value && value != 0)
            {
                flags.Add(property.Name);
            }
        }

        return flags.Count == 0 ? null : flags;
    }

    private static IReadOnlyList<InspectionSideData>? ReadSideData(JsonElement stream)
    {
        if (!stream.TryGetProperty("side_data_list", out var sideDataElement)
            || sideDataElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var sideData = new List<InspectionSideData>();
        foreach (var item in sideDataElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in item.EnumerateObject())
            {
                if (!property.NameEquals("side_data_type"))
                {
                    properties[property.Name] = ElementText(property.Value);
                }
            }

            sideData.Add(new InspectionSideData(
                GetString(item, "side_data_type") ?? "side data",
                properties));
        }

        return sideData.Count == 0 ? null : sideData;
    }

    private static TimeSpan? LongestStreamDuration(IReadOnlyList<InspectionStream> streams)
    {
        TimeSpan? longest = null;
        foreach (var stream in streams)
        {
            if (stream.Duration is { } duration && (longest is null || duration > longest.Value))
            {
                longest = duration;
            }
        }

        return longest;
    }

    private static long? TryGetFileSize(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static double? ParseFrameRate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw == "N/A")
        {
            return null;
        }

        var parts = raw.Split('/');
        if (parts.Length == 2)
        {
            if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator)
                || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator)
                || denominator == 0
                || numerator <= 0)
            {
                return null;
            }

            return numerator / denominator;
        }

        var single = ParseDouble(raw);
        return single is > 0 ? single : null;
    }

    private static TimeSpan? ParseDuration(string? raw)
    {
        if (ParseDouble(raw) is not { } seconds)
        {
            return null;
        }

        if (seconds < 0 || double.IsNaN(seconds) || double.IsInfinity(seconds))
        {
            return null;
        }

        return seconds > TimeSpan.MaxValue.TotalSeconds ? null : TimeSpan.FromSeconds(seconds);
    }

    private static IReadOnlyDictionary<string, string>? ReadTags(JsonElement element)
    {
        if (!element.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tags.EnumerateObject())
        {
            result[tag.Name] = ElementText(tag.Value);
        }

        return result.Count == 0 ? null : result;
    }

    private static string ElementText(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString() ?? string.Empty,
        JsonValueKind.Number => element.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => string.Empty,
        _ => element.GetRawText(),
    };

    private static string? NullIfUnknown(string? value) =>
        string.IsNullOrWhiteSpace(value) || value is "N/A" or "unknown" ? null : value;

    private static int? PositiveOrNull(int? value) => value is > 0 ? value : null;

    private static string? GetString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.String => property.GetString(),
            JsonValueKind.Number => property.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    private static int? GetInt32(JsonElement element, string name)
    {
        if (GetInt64(element, name) is not { } value)
        {
            return null;
        }

        return value is < int.MinValue or > int.MaxValue ? null : (int)value;
    }

    private static int? GetInt32(JsonElement element, string parentName, string name) =>
        element.TryGetProperty(parentName, out var parent) && parent.ValueKind == JsonValueKind.Object
            ? GetInt32(parent, name)
            : null;

    private static long? GetInt64(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.Number when property.TryGetInt64(out var number) => number,
            JsonValueKind.String => ParseLong(property.GetString()),
            _ => null,
        };
    }

    private static double? ParseDouble(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static long? ParseLong(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }
}
