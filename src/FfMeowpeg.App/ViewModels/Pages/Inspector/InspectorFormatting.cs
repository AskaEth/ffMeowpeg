using System.Globalization;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Inspector;

namespace FfMeowpeg.App.ViewModels.Pages.Inspector;

internal static class InspectorFormatting
{
    private static readonly IReadOnlyDictionary<string, string> LanguageNames =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["und"] = "未标注",
            ["zho"] = "中文",
            ["chi"] = "中文",
            ["eng"] = "英语",
            ["jpn"] = "日语",
            ["kor"] = "韩语",
            ["fra"] = "法语",
            ["fre"] = "法语",
            ["deu"] = "德语",
            ["ger"] = "德语",
            ["spa"] = "西班牙语",
            ["rus"] = "俄语",
            ["por"] = "葡萄牙语",
            ["ita"] = "意大利语",
            ["ara"] = "阿拉伯语",
            ["hin"] = "印地语",
            ["tha"] = "泰语",
            ["vie"] = "越南语",
            ["nld"] = "荷兰语",
            ["pol"] = "波兰语",
            ["tur"] = "土耳其语",
        };

    public static string FormatDuration(TimeSpan? duration)
    {
        if (duration is not { } value || value <= TimeSpan.Zero)
        {
            return "—";
        }

        return value.TotalHours >= 1
            ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}"
            : $"{value.Minutes}:{value.Seconds:00}";
    }

    public static string FormatDurationPrecise(TimeSpan? duration)
    {
        if (duration is not { } value || value < TimeSpan.Zero)
        {
            return "—";
        }

        return value.TotalHours >= 1
            ? $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}.{value.Milliseconds:000}"
            : $"{value.Minutes:00}:{value.Seconds:00}.{value.Milliseconds:000}";
    }

    public static string FormatSize(long? bytes)
    {
        if (bytes is not { } value || value < 0)
        {
            return "—";
        }

        return value switch
        {
            >= 1024L * 1024 * 1024 => $"{value / (1024d * 1024 * 1024):0.0} GB",
            >= 1024L * 1024 => $"{value / (1024d * 1024):0.0} MB",
            >= 1024 => $"{value / 1024d:0.0} KB",
            _ => $"{value} B",
        };
    }

    public static string FormatBitRate(long? bitsPerSecond)
    {
        if (bitsPerSecond is not { } value || value <= 0)
        {
            return "—";
        }

        return value switch
        {
            >= 1_000_000 => $"{value / 1_000_000d:0.00} Mbps",
            >= 1_000 => $"{value / 1_000d:0} kbps",
            _ => $"{value} bps",
        };
    }

    public static string FormatFrameRate(double? framesPerSecond)
    {
        if (framesPerSecond is not { } value || value <= 0 || !double.IsFinite(value))
        {
            return "—";
        }

        return $"{value.ToString("0.###", CultureInfo.InvariantCulture)} fps";
    }

    public static string FormatResolution(int? width, int? height) =>
        width is > 0 && height is > 0 ? $"{width} × {height}" : "—";

    public static string FormatBits(int? bits) => bits is > 0 ? $"{bits} bit" : "—";

    public static string FormatSampleRate(int? sampleRate) =>
        sampleRate is > 0 ? $"{sampleRate} Hz" : "—";

    public static string FormatChannels(int? channels, string? layout)
    {
        if (channels is not > 0)
        {
            return "—";
        }

        return string.IsNullOrWhiteSpace(layout)
            ? $"{channels} 声道"
            : $"{channels} 声道（{layout}）";
    }

    public static string KindLabel(MediaStreamKind kind) => kind switch
    {
        MediaStreamKind.Video => "视频",
        MediaStreamKind.Audio => "音频",
        MediaStreamKind.Image => "图像",
        MediaStreamKind.Subtitle => "字幕",
        MediaStreamKind.Data => "数据",
        MediaStreamKind.Attachment => "附件",
        _ => "未知",
    };

    public static string LanguageLabel(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return "—";
        }

        return LanguageNames.TryGetValue(language, out var name)
            ? $"{language}（{name}）"
            : language;
    }

    public static string FormatTimeRange(TimeSpan? start, TimeSpan? end) =>
        $"{FormatDurationPrecise(start)} – {FormatDurationPrecise(end)}";

    public static string FormatDisposition(IReadOnlyList<string>? flags) =>
        flags is { Count: > 0 } ? string.Join("、", flags) : "—";

    public static string FormatTags(IReadOnlyDictionary<string, string>? tags, int limit = 6)
    {
        if (tags is not { Count: > 0 })
        {
            return string.Empty;
        }

        var parts = tags
            .Take(limit)
            .Select(tag => $"{tag.Key}={Sanitize(tag.Value)}");
        var text = string.Join("；", parts);
        return tags.Count > limit ? text + $"；…（共 {tags.Count} 项）" : text;
    }

    public static string FormatSideData(InspectionSideData sideData)
    {
        if (sideData.Properties.Count == 0)
        {
            return sideData.Type;
        }

        var details = string.Join(
            "；",
            sideData.Properties
                .Take(4)
                .Select(property => $"{property.Key}={Sanitize(property.Value)}"));
        return $"{sideData.Type}：{details}";
    }

    public static string Sanitize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var flattened = value.ReplaceLineEndings(" ").Replace('\t', ' ').Trim();
        return flattened.Length <= 160 ? flattened : flattened[..160] + "…";
    }
}
