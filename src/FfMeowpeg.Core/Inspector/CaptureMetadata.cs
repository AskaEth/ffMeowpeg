using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Inspector;

/// <summary>
/// "拍摄与来源" fields for one inspected file: the union of the EXIF capture parameters (still images)
/// and the ffprobe tags (videos, audio, images). Values are display-ready strings; a field the file does
/// not record stays <see langword="null"/> so the UI can show a single "未记录" placeholder instead of a
/// guess. <see cref="ContainerEncoder"/> and <see cref="StreamEncoder"/> keep the original text
/// (<c>Lavf60.16.100</c>, <c>x264 core 164 r3095</c>).
/// </summary>
public sealed record CaptureMetadata(
    string? DeviceMake = null,
    string? DeviceModel = null,
    string? Lens = null,
    string? Iso = null,
    string? Aperture = null,
    string? ShutterSpeed = null,
    string? ExposureBias = null,
    string? FocalLength = null,
    string? CapturedAt = null,
    string? Location = null,
    string? Software = null,
    string? ContainerEncoder = null,
    string? StreamEncoder = null,
    string? Handler = null,
    string? Vendor = null)
{
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(DeviceMake)
        && string.IsNullOrWhiteSpace(DeviceModel)
        && string.IsNullOrWhiteSpace(Lens)
        && string.IsNullOrWhiteSpace(Iso)
        && string.IsNullOrWhiteSpace(Aperture)
        && string.IsNullOrWhiteSpace(ShutterSpeed)
        && string.IsNullOrWhiteSpace(ExposureBias)
        && string.IsNullOrWhiteSpace(FocalLength)
        && string.IsNullOrWhiteSpace(CapturedAt)
        && string.IsNullOrWhiteSpace(Location)
        && string.IsNullOrWhiteSpace(Software)
        && string.IsNullOrWhiteSpace(ContainerEncoder)
        && string.IsNullOrWhiteSpace(StreamEncoder)
        && string.IsNullOrWhiteSpace(Handler)
        && string.IsNullOrWhiteSpace(Vendor);
}

/// <summary>
/// Builds <see cref="CaptureMetadata"/> from a <see cref="FileInspection"/>: EXIF first for the still
/// image extensions the inspector reads, then ffprobe tags for everything the EXIF block does not
/// record. The ffprobe tag view is also available alone through <see cref="FromTags"/> so the mapping
/// can be tested without touching the file system.
/// </summary>
public static class CaptureMetadataReader
{
    private static readonly string[] EncoderTags =
        ["encoder", "writing_library", "writing library", "encoded_library", "encoded library"];

    private static readonly string[] CameraTagPrefixes =
        ["com.apple.quicktime.camera.", "camera.", "Exif.Photo.", "Exif.Image.", "Exif.", "Exif:"];
    private static readonly string[] CameraMakeTags =
        ["make", "cameramake", "com.apple.quicktime.make", "com.android.manufacturer"];
    private static readonly string[] CameraModelTags =
        ["model", "cameramodel", "com.apple.quicktime.model", "com.android.model"];

    private static readonly HashSet<string> ExifImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".tif", ".tiff", ".png",
    };

    /// <summary>
    /// Reads the capture metadata for one inspection. EXIF is attempted for
    /// <c>.jpg/.jpeg/.tif/.tiff/.png</c>; every other file uses its ffprobe tags only. This method never
    /// throws for a missing or damaged file: EXIF failures simply fall back to the tags.
    /// </summary>
    public static CaptureMetadata Read(FileInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);

        var exif = HasExifExtension(inspection.Path)
            ? ExifReader.TryReadFile(inspection.Path)
            : null;

        return Merge(exif, FromTags(inspection));
    }

    /// <summary>
    /// Maps file tags and the unambiguous visual source. A cover image is never treated as the
    /// camera that recorded a video. With multiple videos, keep the track fields on their own tracks.
    /// </summary>
    public static CaptureMetadata FromTags(FileInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);

        var formatTags = inspection.Format.Tags;
        var streams = inspection.Streams;
        var videoCount = inspection.VideoStreamCount;
        var stillImage = inspection.IsStillImageFile;
        var source = videoCount == 1
            ? streams.First(stream => stream.Kind == MediaStreamKind.Video)
            : stillImage && inspection.ImageStreamCount == 1
                ? streams.First(stream => stream.Kind == MediaStreamKind.Image)
                : null;
        var capture = videoCount > 0 || stillImage || streams.Count == 0
            ? CameraFields(formatTags, source?.Tags)
            : new CaptureMetadata(Software: FirstTag(formatTags, "software", "com.apple.quicktime.software"));

        return capture with
        {
            ContainerEncoder = FirstTag(formatTags, "encoder", "encoding_tool", "writing_application", "writing application"),
            StreamEncoder = DistinctStreamValues(streams, ReadStreamEncoder),
            Handler = DistinctStreamValues(streams, stream => FirstTag(stream.Tags, "handler_name")),
            Vendor = FirstTag(formatTags, "vendor"),
        };
    }

    /// <summary>Camera fields recorded on one video stream, without file or sibling-track defaults.</summary>
    public static CaptureMetadata FromVideoTags(InspectionStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return stream.Kind == MediaStreamKind.Video ? CameraFields(stream.Tags) : new CaptureMetadata();
    }

    private static CaptureMetadata CameraFields(
        IReadOnlyDictionary<string, string>? tags,
        IReadOnlyDictionary<string, string>? sourceTags = null)
    {
        var primary = NormalizeCameraTags(tags);
        var source = NormalizeCameraTags(sourceTags);

        bool Conflicts(string[] names) =>
            FirstTag(primary, names) is { } a && FirstTag(source, names) is { } b
            && !string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        if (Conflicts(CameraMakeTags) || Conflicts(CameraModelTags))
        {
            source = null;
        }

        string? Tag(params string[] names) => FirstTag(primary, names) ?? FirstTag(source, names);

        // Preserve recorded units and fractions. In particular, an APEX ApertureValue or
        // ShutterSpeedValue cannot be used directly as an f-number or exposure duration.
        var focal = Tag("focallength");
        var equivalent = Tag("focallengthin35mmfilm", "focallengthin35mmformat",
            "focallength.35mmequivalent");
        if (equivalent is not null)
        {
            focal = focal is null ? $"35 mm 等效 {equivalent}" : $"{focal}（35 mm 等效 {equivalent}）";
        }

        return new CaptureMetadata(
            DeviceMake: Tag(CameraMakeTags),
            DeviceModel: Tag(CameraModelTags),
            Lens: Tag("lensmodel", "lens"),
            Iso: Tag("iso", "isospeedratings", "isospeed", "photographicsensitivity"),
            Aperture: Tag("fnumber", "aperture"),
            ShutterSpeed: Tag("exposuretime", "shutterspeed"),
            ExposureBias: Tag("exposurebiasvalue", "exposurebias", "exposurecompensation"),
            FocalLength: focal,
            CapturedAt: Tag("datetimeoriginal", "com.apple.quicktime.creationdate", "cameradatetime")
                ?? Tag("creationtime"),
            Location: Tag("com.apple.quicktime.location.ISO6709", "location", "locationeng", "com.apple.quicktime.location.name"),
            Software: Tag("software", "com.apple.quicktime.software"));
    }

    // Match spelling variants such as FNumber, f_number and F-Number. Strip only known
    // camera namespaces so unrelated fields that end in "model" cannot be mistaken for a camera.
    private static Dictionary<string, string>? NormalizeCameraTags(IReadOnlyDictionary<string, string>? tags)
    {
        if (tags is null)
        {
            return null;
        }

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, raw) in tags)
        {
            if (Clean(raw) is not { } value || value.Equals("N/A", StringComparison.OrdinalIgnoreCase)
                || value.Equals("unknown", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = key;
            foreach (var prefix in CameraTagPrefixes)
            {
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    name = name[prefix.Length..];
                    break;
                }
            }

            result.TryAdd(name.Replace("_", "").Replace("-", "").Replace(" ", ""), value);
        }

        return result;
    }

    // A codec name (e.g. hevc) identifies a format. Only explicit tags on this particular stream
    // can identify its encoder. A remuxer can also leave a Lavf muxer tag on a copied stream.
    internal static string? ReadStreamEncoder(InspectionStream stream)
    {
        if (stream.Tags is { } tags)
        {
            foreach (var name in EncoderTags)
            {
                if (tags.TryGetValue(name, out var raw) && Clean(raw) is { } value
                    && !value.Equals("unknown", StringComparison.OrdinalIgnoreCase)
                    && !value.Equals("N/A", StringComparison.OrdinalIgnoreCase)
                    && !value.StartsWith("Lavf", StringComparison.OrdinalIgnoreCase))
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static CaptureMetadata Merge(ExifMetadata? exif, CaptureMetadata tags)
    {
        if (exif is null)
        {
            return tags;
        }

        return new CaptureMetadata(
            DeviceMake: exif.Make ?? tags.DeviceMake,
            DeviceModel: exif.Model ?? tags.DeviceModel,
            Lens: exif.Lens ?? tags.Lens,
            Iso: exif.Iso ?? tags.Iso,
            Aperture: exif.Aperture ?? tags.Aperture,
            ShutterSpeed: exif.ShutterSpeed ?? tags.ShutterSpeed,
            ExposureBias: exif.ExposureBias ?? tags.ExposureBias,
            FocalLength: exif.FocalLength ?? tags.FocalLength,
            CapturedAt: exif.CapturedAt ?? tags.CapturedAt,
            Location: exif.Location ?? tags.Location,
            Software: exif.Software ?? tags.Software,
            ContainerEncoder: tags.ContainerEncoder,
            StreamEncoder: tags.StreamEncoder,
            Handler: tags.Handler,
            Vendor: tags.Vendor);
    }

    private static bool HasExifExtension(string path)
    {
        try
        {
            return ExifImageExtensions.Contains(Path.GetExtension(path));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string? FirstTag(
        IReadOnlyDictionary<string, string>? tags,
        params string[] names)
    {
        if (tags is null)
        {
            return null;
        }

        foreach (var name in names)
        {
            if (tags.TryGetValue(name, out var value) && Clean(value) is { } clean)
            {
                return clean;
            }
        }

        return null;
    }

    private static string? DistinctStreamValues(
        IReadOnlyList<InspectionStream> streams,
        Func<InspectionStream, string?> read)
    {
        var values = streams.Select(read).OfType<string>().Distinct(StringComparer.Ordinal);
        var combined = string.Join("；", values);
        return combined.Length == 0 ? null : combined;
    }

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Replace("\0", string.Empty, StringComparison.Ordinal).Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }
}
