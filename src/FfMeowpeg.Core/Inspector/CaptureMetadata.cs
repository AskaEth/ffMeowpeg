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
    string? Handler = null)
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
        && string.IsNullOrWhiteSpace(Handler);
}

/// <summary>
/// Builds <see cref="CaptureMetadata"/> from a <see cref="FileInspection"/>: EXIF first for the still
/// image extensions the inspector reads, then ffprobe tags for everything the EXIF block does not
/// record. The ffprobe tag view is also available alone through <see cref="FromTags"/> so the mapping
/// can be tested without touching the file system.
/// </summary>
public static class CaptureMetadataReader
{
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
    /// Maps the ffprobe tags of an inspection, without reading the file. Values are returned verbatim
    /// (trimmed) so an encoder string such as <c>Lavf60.16.100</c> is never parsed or normalized.
    /// </summary>
    public static CaptureMetadata FromTags(FileInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);

        var formatTags = inspection.Format.Tags;
        var streams = inspection.Streams;

        var containerEncoder = FirstTag(formatTags, "encoder");
        var vendor = FirstTag(formatTags, "vendor");
        var streamEncoders = DistinctStreamTag(streams, "encoder");

        var streamEncoder = streamEncoders ?? (containerEncoder is not null ? vendor : null);
        containerEncoder ??= streamEncoders is null ? vendor : null;

        return new CaptureMetadata(
            DeviceMake: FirstTag(formatTags, "make", "com.apple.quicktime.make", "com.android.manufacturer")
                ?? FirstStreamTag(streams, "make", "com.apple.quicktime.make", "com.android.manufacturer"),
            DeviceModel: FirstTag(formatTags, "model", "com.apple.quicktime.model", "com.android.model")
                ?? FirstStreamTag(streams, "model", "com.apple.quicktime.model", "com.android.model"),
            CapturedAt: FirstTag(formatTags, "creation_time", "com.apple.quicktime.creationdate")
                ?? FirstStreamTag(streams, "creation_time"),
            Software: FirstTag(formatTags, "software", "com.apple.quicktime.software"),
            ContainerEncoder: containerEncoder,
            StreamEncoder: streamEncoder,
            Handler: DistinctStreamTag(streams, "handler_name"));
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
            Handler: tags.Handler);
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

    private static string? FirstStreamTag(
        IReadOnlyList<InspectionStream> streams,
        params string[] names)
    {
        foreach (var stream in streams)
        {
            foreach (var name in names)
            {
                if (stream.Tags is not null
                    && stream.Tags.TryGetValue(name, out var value)
                    && Clean(value) is { } clean)
                {
                    return clean;
                }
            }
        }

        return null;
    }

    private static string? DistinctStreamTag(IReadOnlyList<InspectionStream> streams, string name)
    {
        var values = new List<string>();
        foreach (var stream in streams)
        {
            if (stream.Tags is not null
                && stream.Tags.TryGetValue(name, out var value)
                && Clean(value) is { } clean
                && !values.Contains(clean, StringComparer.Ordinal))
            {
                values.Add(clean);
            }
        }

        return values.Count == 0 ? null : string.Join("；", values);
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
