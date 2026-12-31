using System.Globalization;
using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Inspector;

/// <summary>
/// The display rules shared by the inspector row and its detail view.
/// </summary>
/// <remarks>
/// <para>
/// Keeping the rules here (instead of inside the WinUI view models) makes them testable on the CI host and
/// gives the row and the overview one definition of "what a still image should show".
/// </para>
/// <para>
/// A still image has no meaningful container duration or bit rate, and its frame rate is only ffprobe's
/// default <c>avg_frame_rate=25/1</c> for a one-frame stream. The counts are listed per type so an image is
/// never reported as a video stream.
/// </para>
/// </remarks>
public static class InspectionDisplay
{
    /// <summary>Placeholder used when a value is hidden on purpose.</summary>
    public const string HiddenValue = "—";

    /// <summary>e.g. <c>视频 1、图像 0、音频 1、字幕 0</c>.</summary>
    public static string DescribeStreamCounts(FileInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        return $"视频 {inspection.VideoStreamCount}、图像 {inspection.ImageStreamCount}"
            + $"、音频 {inspection.AudioStreamCount}、字幕 {inspection.SubtitleStreamCount}";
    }

    /// <summary>Container duration to show, or <c>null</c> when the file is a still image.</summary>
    public static TimeSpan? DurationForDisplay(FileInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        return inspection.IsStillImageFile ? null : inspection.Format.Duration;
    }

    /// <summary>Container bit rate to show, or <c>null</c> when the file is a still image.</summary>
    public static long? BitRateForDisplay(FileInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        return inspection.IsStillImageFile ? null : inspection.Format.BitRate;
    }

    /// <summary>
    /// A document with no streams but an ffprobe <c>error</c> object describes an unreadable file (for
    /// example a truncated MP4 whose moov atom is missing). The page shows it as a failure so the
    /// diagnostics reach the row summary instead of an all-dash "parsed" row.
    /// </summary>
    public static bool HasNothingToInspect(FileInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        return inspection.Streams.Count == 0 && inspection.Diagnostics.Count > 0;
    }

    /// <summary>All diagnostics, one per line, for the row tooltip and the failure InfoBar.</summary>
    public static string DescribeDiagnostics(FileInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        return string.Join(Environment.NewLine, inspection.Diagnostics);
    }

    /// <summary>
    /// A still image stream only has ffprobe's synthetic frame rate; only real video/animation shows it.
    /// </summary>
    public static bool ShowsFrameRate(InspectionStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return stream.Kind != MediaStreamKind.Image && stream.FrameRate is > 0;
    }

    /// <summary>Show missing encoder metadata explicitly for video, audio and image tracks.</summary>
    public static string? EncoderForDisplay(InspectionStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return CaptureMetadataReader.ReadStreamEncoder(stream)
            ?? (stream.Kind is MediaStreamKind.Video or MediaStreamKind.Audio or MediaStreamKind.Image ? "未记录" : null);
    }

    /// <summary>Only reports signalling present on the stream. No frame scan or image decoding.</summary>
    public static IReadOnlyDictionary<string, string> HdrFields(InspectionStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var fields = new Dictionary<string, string>();
        if (stream.Kind is not (MediaStreamKind.Video or MediaStreamKind.Image))
        {
            return fields;
        }

        if (stream.HdrFormat is { } format)
        {
            fields["HDR"] = format;
        }

        foreach (var item in stream.SideData ?? [])
        {
            var properties = item.Properties;
            if (item.Type.Equals("Mastering display metadata", StringComparison.OrdinalIgnoreCase))
            {
                AddLuminance(fields, "母版最低亮度", properties.GetValueOrDefault("min_luminance"), allowZero: true);
                AddLuminance(fields, "母版最高亮度", properties.GetValueOrDefault("max_luminance"));
            }
            else if (item.Type.Equals("Content light level metadata", StringComparison.OrdinalIgnoreCase))
            {
                AddLuminance(fields, "MaxCLL", properties.GetValueOrDefault("max_content"));
                AddLuminance(fields, "MaxFALL", properties.GetValueOrDefault("max_average"));
            }
            else if (item.Type.Equals("DOVI configuration record", StringComparison.OrdinalIgnoreCase))
            {
                if (byte.TryParse(properties.GetValueOrDefault("dv_profile"), out var profile))
                {
                    fields["杜比视界档次"] = $"Profile {profile}";
                }

                if (byte.TryParse(properties.GetValueOrDefault("dv_level"), out var level))
                {
                    fields["杜比视界级别"] = $"Level {level}";
                }
            }
        }

        return fields;
    }

    // ffprobe emits mastering luminance as a rational and MaxCLL / MaxFALL as integers.
    private static void AddLuminance(Dictionary<string, string> fields, string label, string? raw, bool allowZero = false)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        var parts = raw.Split('/', 2);
        var denominator = 1d;
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator)
            || (parts.Length == 2 && !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out denominator))
            || denominator <= 0 || !double.IsFinite(denominator))
        {
            return;
        }

        var value = numerator / denominator;
        if (double.IsFinite(value) && (value > 0 || (value == 0 && allowZero)))
        {
            fields[label] = value.ToString("0.######", CultureInfo.InvariantCulture) + " cd/m²";
        }
    }

    /// <summary>A still image stream has no stream bit rate worth showing.</summary>
    public static bool ShowsBitRate(InspectionStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return stream.Kind != MediaStreamKind.Image && stream.BitRate is > 0;
    }
}
