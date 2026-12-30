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

    /// <summary>A still image stream has no stream bit rate worth showing.</summary>
    public static bool ShowsBitRate(InspectionStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return stream.Kind != MediaStreamKind.Image && stream.BitRate is > 0;
    }
}
