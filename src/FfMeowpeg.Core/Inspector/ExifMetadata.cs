namespace FfMeowpeg.Core.Inspector;

/// <summary>
/// Capture fields read from a still image's EXIF block. Values are already display-formatted
/// (<c>f/1.8</c>, <c>1/125 s</c>, <c>24 mm</c>); a field the file does not record stays
/// <see langword="null"/> instead of a guess. <see cref="ExifReader"/> never throws for a damaged file,
/// it returns <see langword="null"/> instead.
/// </summary>
public sealed record ExifMetadata(
    string? Make = null,
    string? Model = null,
    string? Lens = null,
    string? Iso = null,
    string? Aperture = null,
    string? ShutterSpeed = null,
    string? ExposureBias = null,
    string? FocalLength = null,
    string? CapturedAt = null,
    string? Location = null,
    string? Software = null)
{
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(Make)
        && string.IsNullOrWhiteSpace(Model)
        && string.IsNullOrWhiteSpace(Lens)
        && string.IsNullOrWhiteSpace(Iso)
        && string.IsNullOrWhiteSpace(Aperture)
        && string.IsNullOrWhiteSpace(ShutterSpeed)
        && string.IsNullOrWhiteSpace(ExposureBias)
        && string.IsNullOrWhiteSpace(FocalLength)
        && string.IsNullOrWhiteSpace(CapturedAt)
        && string.IsNullOrWhiteSpace(Location)
        && string.IsNullOrWhiteSpace(Software);
}
