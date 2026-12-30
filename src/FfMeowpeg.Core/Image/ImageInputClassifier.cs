using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Image;

/// <summary>
/// Decides whether a probed input is a single still image. Still formats that ffprobe reports as a
/// one-stream video (AVIF in the mov family, WebP/GIF/JXL pipes) have no duration; a real video keeps
/// its duration. An attached cover picture is an Image stream next to a Video stream and must not turn
/// the video into a still.
/// </summary>
public static class ImageInputClassifier
{
    private static readonly HashSet<string> SingleImageCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "av1", "webp", "gif", "bmp", "tiff", "jpegxl", "jxl", "ico", "png", "mjpeg",
    };

    public static bool IsStillImage(MediaInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);

        var streams = info.Streams ?? Array.Empty<MediaStreamInfo>();
        var formatName = info.FormatName ?? string.Empty;
        if (formatName.Contains("image2", StringComparison.OrdinalIgnoreCase)
            || formatName.Contains("_pipe", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var hasImageStream = streams.Any(stream => stream.Kind == MediaStreamKind.Image);
        var videoStreams = streams.Where(stream => stream.Kind == MediaStreamKind.Video).ToList();

        if (videoStreams.Count == 0)
        {
            return hasImageStream;
        }

        if (hasImageStream)
        {
            // attached_pic cover art next to a real video stream.
            return false;
        }

        if (info.Duration is { } duration && duration > TimeSpan.Zero)
        {
            return false;
        }

        return videoStreams.Count == 1
            && SingleImageCodecs.Contains(videoStreams[0].CodecName);
    }
}
