namespace FfMeowpeg.Core.Tests.SmokeSupport;

/// <summary>
/// Generates the tiny lavfi inputs the smoke suite shares: a 1-2 s 320x240 clip with audio, a clip that
/// carries a QuickTime <c>tmcd</c> timecode track, a 6 s stereo wave, a still PNG, a JPEG with GPS EXIF and
/// subtitle files. Sources are cached per test so several cases in one class do not rebuild them.
/// </summary>
public sealed class SmokeSources
{
    private readonly string _directory;
    private readonly Action<string, IReadOnlyList<string>> _runFfmpeg;
    private readonly Dictionary<string, string> _cache = new(StringComparer.Ordinal);

    public SmokeSources(string directory, Action<string, IReadOnlyList<string>> runFfmpeg)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
        _runFfmpeg = runFfmpeg ?? throw new ArgumentNullException(nameof(runFfmpeg));
    }

    /// <summary>2 s 320x240 H.264 + AAC clip; the generic source for video and audio cases.</summary>
    public string Video(int seconds = 2) =>
        Get($"video-{seconds}", () => BuildVideo(seconds));

    /// <summary>Same clip plus a <c>tmcd</c> data stream, the Sony XAVC shape the video builder must map around.</summary>
    public string TmcdVideo() => Get("video-tmcd", BuildTmcdVideo);

    /// <summary>6 s stereo 48 kHz sine; long enough for a split at 2 s and 4 s.</summary>
    public string Wave(double seconds = 6) =>
        Get($"audio-{seconds}", () => BuildWave(seconds));

    /// <summary>320x240 PNG still with a gradient, used for animated and palette cases.</summary>
    public string StillPng() => Get("still.png", BuildStillPng);

    /// <summary>320x240 JPEG whose APP1 segment carries orientation 6 and a GPS IFD.</summary>
    public string GpsJpeg() => Get("gps.jpg", BuildGpsJpeg);

    public string Subtitle(string fileName, string content)
    {
        var path = Path.Combine(_directory, fileName);
        File.WriteAllText(path, content);
        return path;
    }

    private string Get(string key, Func<string> factory)
    {
        if (_cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var path = factory();
        _cache[key] = path;
        return path;
    }

    private string BuildVideo(int seconds)
    {
        var path = Path.Combine(_directory, $"video-{seconds}.mp4");
        _runFfmpeg(
            $"source-video-{seconds}s",
            [
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-f", "lavfi", "-i", $"testsrc2=s=320x240:d={seconds}:r=25",
                "-f", "lavfi", "-i", $"sine=frequency=440:sample_rate=48000:duration={seconds}",
                "-shortest",
                "-c:v", "libx264", "-preset", "ultrafast", "-crf", "30", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "128k",
                path,
            ]);
        return path;
    }

    private string BuildTmcdVideo()
    {
        var path = Path.Combine(_directory, "video-tmcd.mp4");
        _runFfmpeg(
            "source-video-tmcd",
            [
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-f", "lavfi", "-i", "testsrc2=s=320x240:d=2:r=25",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=2",
                "-timecode", "01:00:00:00",
                "-c:v", "libx264", "-preset", "ultrafast", "-crf", "30", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "128k",
                path,
            ]);
        return path;
    }

    private string BuildWave(double seconds)
    {
        var path = Path.Combine(_directory, $"audio-{seconds}.wav");
        _runFfmpeg(
            $"source-wave-{seconds}s",
            [
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-f", "lavfi", "-i", $"sine=frequency=440:sample_rate=48000:duration={seconds}",
                "-ac", "2", "-c:a", "pcm_s16le",
                path,
            ]);
        return path;
    }

    private string BuildStillPng()
    {
        var path = Path.Combine(_directory, "still.png");
        _runFfmpeg(
            "source-still-png",
            [
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-f", "lavfi", "-i", "testsrc2=s=320x240:d=1:r=10",
                "-frames:v", "1",
                path,
            ]);
        return path;
    }

    private string BuildGpsJpeg()
    {
        var path = Path.Combine(_directory, "gps.jpg");
        _runFfmpeg(
            "source-gps-jpeg",
            [
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-f", "lavfi", "-i", "testsrc2=s=320x240:d=1:r=10",
                "-frames:v", "1", "-q:v", "2",
                path,
            ]);
        ExifJpegInjector.InjectGpsExif(path);
        return path;
    }
}
