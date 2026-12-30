using System.Globalization;
using System.Text.Json;

namespace FfMeowpeg.Core.Tests.SmokeSupport;

/// <summary>Small readers for the pieces of ffprobe's JSON output the smoke cases assert on.</summary>
internal static class FfprobeJson
{
    public static IReadOnlyList<JsonElement> Streams(JsonDocument document) =>
        document.RootElement.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array
            ? streams.EnumerateArray().ToArray()
            : [];

    public static JsonElement RequireStream(JsonDocument document, string codecType)
    {
        foreach (var stream in Streams(document))
        {
            if (string.Equals(Text(stream, "codec_type"), codecType, StringComparison.OrdinalIgnoreCase))
            {
                return stream;
            }
        }

        throw new InvalidOperationException(
            $"ffprobe 结果中没有 {codecType} 流：{document.RootElement.GetRawText()}");
    }

    public static JsonElement RequireFormat(JsonDocument document) =>
        document.RootElement.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.Object
            ? format
            : throw new InvalidOperationException($"ffprobe 结果中没有 format：{document.RootElement.GetRawText()}");

    public static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static double? Number(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out var number) => number,
            JsonValueKind.String when double.TryParse(
                value.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var parsed) => parsed,
            _ => null,
        };
    }
}
