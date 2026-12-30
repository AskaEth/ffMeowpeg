using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Media;

public static class FfprobeMediaParser
{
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

    public static MediaInfo Parse(string json, string path)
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

        string formatName = "unknown";
        string? formatLongName = null;
        TimeSpan? duration = null;
        long? sizeBytes = null;
        long? bitRate = null;
        IReadOnlyDictionary<string, string>? tags = null;

        if (root.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.Object)
        {
            formatName = GetString(format, "format_name") ?? "unknown";
            formatLongName = GetString(format, "format_long_name");
            duration = ParseDuration(GetString(format, "duration"));
            sizeBytes = ParseLong(GetString(format, "size"));
            bitRate = ParseLong(GetString(format, "bit_rate"));
            tags = ReadTags(format);
        }

        var streams = new List<MediaStreamInfo>();
        if (root.TryGetProperty("streams", out var streamsElement) && streamsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var stream in streamsElement.EnumerateArray())
            {
                if (stream.ValueKind == JsonValueKind.Object)
                {
                    streams.Add(ParseStream(stream, formatName));
                }
            }
        }

        duration ??= LongestStreamDuration(streams);

        return new MediaInfo(
            path,
            formatName,
            formatLongName,
            duration,
            sizeBytes,
            bitRate,
            streams.Count == 0 ? null : streams,
            tags);
    }

    private static MediaStreamInfo ParseStream(JsonElement stream, string formatName)
    {
        var tags = ReadTags(stream);
        var pixelFormat = GetString(stream, "pix_fmt");
        var sampleFormat = GetString(stream, "sample_fmt");
        var color = new ColorInfo(
            NullIfUnknown(GetString(stream, "color_range")),
            NullIfUnknown(GetString(stream, "color_space")),
            NullIfUnknown(GetString(stream, "color_transfer")),
            NullIfUnknown(GetString(stream, "color_primaries")));

        return new MediaStreamInfo(
            Index: GetInt32(stream, "index") ?? 0,
            Kind: MapKind(GetString(stream, "codec_type"), stream, formatName),
            CodecName: GetString(stream, "codec_name") ?? "unknown",
            CodecLongName: GetString(stream, "codec_long_name"),
            Profile: GetString(stream, "profile"),
            Width: GetInt32(stream, "width"),
            Height: GetInt32(stream, "height"),
            FrameRate: ParseFrameRate(GetString(stream, "avg_frame_rate"))
                ?? ParseFrameRate(GetString(stream, "r_frame_rate")),
            BitDepth: ResolveBitDepth(stream, pixelFormat, sampleFormat),
            PixelFormat: pixelFormat,
            SampleFormat: sampleFormat,
            SampleRate: GetInt32(stream, "sample_rate"),
            Channels: GetInt32(stream, "channels"),
            ChannelLayout: GetString(stream, "channel_layout"),
            Duration: ParseDuration(GetString(stream, "duration")),
            BitRate: ParseLong(GetString(stream, "bit_rate")),
            Language: tags is not null && tags.TryGetValue("language", out var language) ? language : null,
            Rotation: ReadRotation(stream, tags),
            Color: color.Range is null && color.Space is null && color.Transfer is null && color.Primaries is null
                ? null
                : color,
            Tags: tags);
    }

    private static MediaStreamKind MapKind(string? codecType, JsonElement stream, string formatName)
    {
        if (GetInt32(stream, "disposition", "attached_pic") == 1)
        {
            return MediaStreamKind.Image;
        }

        if (IsImageContainer(formatName) && codecType == "video")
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

    private static bool IsImageContainer(string formatName) =>
        formatName.Contains("image2", StringComparison.OrdinalIgnoreCase)
        || formatName.Contains("_pipe", StringComparison.OrdinalIgnoreCase);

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

        return sampleFormat switch
        {
            "u8" or "u8p" => 8,
            "s16" or "s16p" => 16,
            "s32" or "s32p" => 32,
            "s64" or "s64p" => 64,
            _ => null,
        };
    }

    private static int? ReadRotation(JsonElement stream, IReadOnlyDictionary<string, string>? tags)
    {
        if (tags is not null && tags.TryGetValue("rotate", out var rotateTag)
            && int.TryParse(rotateTag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tagged))
        {
            return tagged;
        }

        if (!stream.TryGetProperty("side_data_list", out var sideData) || sideData.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in sideData.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("rotation", out var rotation))
            {
                continue;
            }

            if (rotation.ValueKind == JsonValueKind.Number)
            {
                return (int)Math.Round(rotation.GetDouble(), MidpointRounding.AwayFromZero);
            }

            if (rotation.ValueKind == JsonValueKind.String
                && int.TryParse(rotation.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    private static TimeSpan? LongestStreamDuration(IReadOnlyList<MediaStreamInfo> streams)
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
            result[tag.Name] = tag.Value.ValueKind == JsonValueKind.String
                ? tag.Value.GetString() ?? string.Empty
                : tag.Value.GetRawText();
        }

        return result.Count == 0 ? null : result;
    }

    private static string? NullIfUnknown(string? value) =>
        string.IsNullOrWhiteSpace(value) || value is "N/A" or "unknown" ? null : value;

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
