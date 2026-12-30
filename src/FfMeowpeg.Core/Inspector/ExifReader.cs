using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace FfMeowpeg.Core.Inspector;

/// <summary>
/// Minimal, dependency-free EXIF reader for still images. It understands the three containers the
/// inspector accepts: JPEG APP1 (<c>Exif\0\0</c>), a bare TIFF file and the PNG <c>eXIf</c> chunk.
/// </summary>
/// <remarks>
/// <para>
/// Only the tags the inspector displays are extracted. Unknown tags are skipped by their type size, and
/// every offset is checked against the container; a truncated or inconsistent file yields
/// <see langword="null"/> (or a field left <see langword="null"/>) instead of an exception. BigTIFF and
/// maker notes (Sony <c>rtmd</c>, HEIC) are deliberately out of scope.
/// </para>
/// <para>
/// RATIONAL values are formatted here so the display rule lives in one testable place:
/// <c>1/125 s</c>, <c>f/1.8</c>, <c>24 mm</c>, <c>31.230278°N</c>.
/// </para>
/// </remarks>
public static class ExifReader
{
    private const ushort TagMake = 0x010F;
    private const ushort TagModel = 0x0110;
    private const ushort TagSoftware = 0x0131;
    private const ushort TagDateTime = 0x0132;
    private const ushort TagExifIfd = 0x8769;
    private const ushort TagGpsIfd = 0x8825;
    private const ushort TagExposureTime = 0x829A;
    private const ushort TagFNumber = 0x829D;
    private const ushort TagExposureBias = 0x9204;
    private const ushort TagIsoSpeedRatings = 0x8827;
    private const ushort TagIsoSpeed = 0x8833;
    private const ushort TagFocalLength = 0x920A;
    private const ushort TagFocalLength35mm = 0xA405;
    private const ushort TagLensModel = 0xA434;
    private const ushort TagDateTimeOriginal = 0x9003;
    private const ushort TagGpsLatitudeRef = 0x0001;
    private const ushort TagGpsLatitude = 0x0002;
    private const ushort TagGpsLongitudeRef = 0x0003;
    private const ushort TagGpsLongitude = 0x0004;

    private const ushort TypeByte = 1;
    private const ushort TypeAscii = 2;
    private const ushort TypeShort = 3;
    private const ushort TypeLong = 4;
    private const ushort TypeRational = 5;
    private const ushort TypeSByte = 6;
    private const ushort TypeUndefined = 7;
    private const ushort TypeSShort = 8;
    private const ushort TypeSLong = 9;
    private const ushort TypeSRational = 10;
    private const ushort TypeFloat = 11;
    private const ushort TypeDouble = 12;

    /// <summary>Guards against a nonsense entry count allocating unbounded memory.</summary>
    private const int MaxIfdEntries = 1024;

    /// <summary>Guards against a nonsense value count; EXIF strings and arrays are far smaller.</summary>
    private const int MaxEntryValueBytes = 64 * 1024;

    private const int MaxPngExifChunkBytes = 16 * 1024 * 1024;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// Reads EXIF from an already loaded image (JPEG, TIFF or PNG). Returns <see langword="null"/> when
    /// there is no EXIF block or it cannot be parsed.
    /// </summary>
    public static ExifMetadata? TryRead(ReadOnlySpan<byte> image)
    {
        if (image.IsEmpty)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(image.ToArray(), writable: false);
            return TryRead(stream);
        }
        catch (Exception)
        {
            // Best effort: a damaged image simply has no capture metadata.
            return null;
        }
    }

    /// <summary>
    /// Reads EXIF from a seekable stream. Returns <see langword="null"/> when there is no EXIF block or
    /// it cannot be parsed.
    /// </summary>
    public static ExifMetadata? TryRead(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        try
        {
            return stream.CanSeek ? TryReadCore(stream, stream.Length) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads EXIF from a file. The file is opened read-only and any IO/format failure becomes
    /// <see langword="null"/>; the caller never has to guard the call.
    /// </summary>
    public static ExifMetadata? TryReadFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 4096,
                FileOptions.SequentialScan);
            return TryRead(stream);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static ExifMetadata? TryReadCore(Stream stream, long length)
    {
        Span<byte> header = stackalloc byte[8];
        if (length < header.Length || !ReadAt(stream, 0, header))
        {
            return null;
        }

        if (header[0] == 0xFF && header[1] == 0xD8)
        {
            return ReadJpeg(stream, length);
        }

        if (header.SequenceEqual(PngSignature))
        {
            return ReadPng(stream, length);
        }

        if ((header[0] == (byte)'I' && header[1] == (byte)'I')
            || (header[0] == (byte)'M' && header[1] == (byte)'M'))
        {
            return ParseTiff(new StreamTiffSource(stream, length));
        }

        return null;
    }

    private static ExifMetadata? ReadJpeg(Stream stream, long length)
    {
        long position = 2;
        Span<byte> marker = stackalloc byte[2];
        Span<byte> segmentLengthBytes = stackalloc byte[2];

        while (position + 2 <= length)
        {
            if (!ReadAt(stream, position, marker))
            {
                return null;
            }

            if (marker[0] != 0xFF)
            {
                position++;
                continue;
            }

            var code = marker[1];
            position += 2;

            if (code == 0xFF)
            {
                // Fill byte: re-read the second 0xFF as the next marker prefix.
                position--;
                continue;
            }

            if (code == 0x00)
            {
                // Stuffed 0xFF inside entropy-coded data; not a marker.
                continue;
            }

            if (code == 0xD8 || code == 0x01 || (code is >= 0xD0 and <= 0xD7))
            {
                continue;
            }

            if (code == 0xD9 || code == 0xDA)
            {
                // EOI or start of scan: no EXIF APP1 before the image data.
                return null;
            }

            if (position + 2 > length || !ReadAt(stream, position, segmentLengthBytes))
            {
                return null;
            }

            var segmentLength = (segmentLengthBytes[0] << 8) | segmentLengthBytes[1];
            if (segmentLength < 2)
            {
                return null;
            }

            var payloadLength = segmentLength - 2;
            var payloadStart = position + 2;
            if (payloadStart + payloadLength > length)
            {
                return null;
            }

            if (code == 0xE1 && payloadLength >= 6)
            {
                var payload = new byte[payloadLength];
                if (ReadAt(stream, payloadStart, payload))
                {
                    if (payload[0] == (byte)'E'
                        && payload[1] == (byte)'x'
                        && payload[2] == (byte)'i'
                        && payload[3] == (byte)'f'
                        && payload[4] == 0
                        && payload[5] == 0)
                    {
                        var metadata = ParseTiff(new MemoryTiffSource(payload, 6));
                        if (metadata is not null)
                        {
                            return metadata;
                        }
                    }
                }
            }

            position = payloadStart + payloadLength;
        }

        return null;
    }

    private static ExifMetadata? ReadPng(Stream stream, long length)
    {
        long position = 8;
        Span<byte> chunkHeader = stackalloc byte[8];

        while (position + 8 <= length)
        {
            if (!ReadAt(stream, position, chunkHeader))
            {
                return null;
            }

            var chunkLength = BinaryPrimitives.ReadUInt32BigEndian(chunkHeader[..4]);
            var chunkType = Encoding.ASCII.GetString(chunkHeader[4..8]);
            position += 8;

            if (position + chunkLength + 4 > length)
            {
                return null;
            }

            if (chunkType == "eXIf")
            {
                if (chunkLength > MaxPngExifChunkBytes)
                {
                    return null;
                }

                var payload = new byte[(int)chunkLength];
                if (!ReadAt(stream, position, payload))
                {
                    return null;
                }

                var offset = payload.Length >= 6
                    && payload[0] == (byte)'E'
                    && payload[1] == (byte)'x'
                    && payload[2] == (byte)'i'
                    && payload[3] == (byte)'f'
                    && payload[4] == 0
                    && payload[5] == 0
                        ? 6
                        : 0;

                var metadata = ParseTiff(new MemoryTiffSource(payload, offset));
                if (metadata is not null)
                {
                    return metadata;
                }
            }
            else if (chunkType == "IEND")
            {
                return null;
            }

            position += chunkLength + 4;
        }

        return null;
    }

    private static ExifMetadata? ParseTiff(ITiffSource source)
    {
        Span<byte> header = stackalloc byte[8];
        if (source.Length < header.Length || !source.TryRead(0, header))
        {
            return null;
        }

        bool littleEndian;
        if (header[0] == (byte)'I' && header[1] == (byte)'I')
        {
            littleEndian = true;
        }
        else if (header[0] == (byte)'M' && header[1] == (byte)'M')
        {
            littleEndian = false;
        }
        else
        {
            return null;
        }

        if (ReadUInt16(header[2..4], littleEndian) != 42)
        {
            // BigTIFF (43) is not supported.
            return null;
        }

        var ifd0Offset = ReadUInt32(header[4..8], littleEndian);
        var ifd0 = ReadIfd(source, ifd0Offset, littleEndian);
        if (ifd0 is null)
        {
            return null;
        }

        var exifIfd = ReadPointerIfd(source, ifd0, TagExifIfd, littleEndian);
        var gpsIfd = ReadPointerIfd(source, ifd0, TagGpsIfd, littleEndian);

        var make = Ascii(ifd0, TagMake);
        var model = Ascii(ifd0, TagModel);
        var software = Ascii(ifd0, TagSoftware);
        var capturedAt = NormalizeDateTime(
            Ascii(exifIfd, TagDateTimeOriginal) ?? Ascii(ifd0, TagDateTime));

        var iso = UIntValue(exifIfd, TagIsoSpeedRatings, littleEndian)
            ?? UIntValue(exifIfd, TagIsoSpeed, littleEndian);

        var focalLength35mm = UIntValue(exifIfd, TagFocalLength35mm, littleEndian);
        var focalLength = FormatFocalLength(
            RationalValue(exifIfd, TagFocalLength, littleEndian),
            focalLength35mm);

        var metadata = new ExifMetadata(
            Make: make,
            Model: model,
            Lens: Ascii(exifIfd, TagLensModel),
            Iso: iso is > 0 ? iso.Value.ToString(CultureInfo.InvariantCulture) : null,
            Aperture: FormatAperture(RationalValue(exifIfd, TagFNumber, littleEndian)),
            ShutterSpeed: FormatShutter(RationalValue(exifIfd, TagExposureTime, littleEndian)),
            ExposureBias: FormatExposureBias(SignedRationalValue(exifIfd, TagExposureBias, littleEndian)),
            FocalLength: focalLength,
            CapturedAt: capturedAt,
            Location: FormatLocation(gpsIfd, littleEndian),
            Software: software);

        return metadata.IsEmpty ? null : metadata;
    }

    private static Dictionary<ushort, IfdEntry>? ReadPointerIfd(
        ITiffSource source,
        IReadOnlyDictionary<ushort, IfdEntry> ifd,
        ushort tag,
        bool littleEndian)
    {
        if (!ifd.TryGetValue(tag, out var entry)
            || entry.Type != TypeLong
            || entry.Value.Length < 4)
        {
            return null;
        }

        return ReadIfd(source, ReadUInt32(entry.Value, littleEndian), littleEndian);
    }

    private static Dictionary<ushort, IfdEntry>? ReadIfd(ITiffSource source, long offset, bool littleEndian)
    {
        Span<byte> countBytes = stackalloc byte[2];
        if (offset < 0 || !source.TryRead(offset, countBytes))
        {
            return null;
        }

        var count = ReadUInt16(countBytes, littleEndian);
        if (count == 0)
        {
            return new Dictionary<ushort, IfdEntry>();
        }

        if (count > MaxIfdEntries)
        {
            return null;
        }

        var entries = new Dictionary<ushort, IfdEntry>(count);
        Span<byte> entryBytes = stackalloc byte[12];

        for (var index = 0; index < count; index++)
        {
            var entryOffset = offset + 2 + index * 12L;
            if (!source.TryRead(entryOffset, entryBytes))
            {
                return null;
            }

            var tag = ReadUInt16(entryBytes[..2], littleEndian);
            var type = ReadUInt16(entryBytes[2..4], littleEndian);
            var valueCount = ReadUInt32(entryBytes[4..8], littleEndian);
            var typeSize = TypeSize(type);
            if (typeSize == 0 || valueCount == 0)
            {
                continue;
            }

            var totalSize = (long)typeSize * valueCount;
            if (totalSize <= 0 || totalSize > MaxEntryValueBytes)
            {
                continue;
            }

            byte[] value;
            if (totalSize <= 4)
            {
                value = entryBytes.Slice(8, (int)totalSize).ToArray();
            }
            else
            {
                var valueOffset = ReadUInt32(entryBytes[8..12], littleEndian);
                value = new byte[(int)totalSize];
                if (!source.TryRead(valueOffset, value))
                {
                    continue;
                }
            }

            entries[tag] = new IfdEntry(type, valueCount, value);
        }

        return entries;
    }

    private static int TypeSize(ushort type) => type switch
    {
        TypeByte or TypeAscii or TypeSByte or TypeUndefined => 1,
        TypeShort or TypeSShort => 2,
        TypeLong or TypeSLong or TypeFloat => 4,
        TypeRational or TypeSRational or TypeDouble => 8,
        _ => 0,
    };

    private static string? Ascii(IReadOnlyDictionary<ushort, IfdEntry>? ifd, ushort tag)
    {
        if (ifd is null
            || !ifd.TryGetValue(tag, out var entry)
            || entry.Type != TypeAscii
            || entry.Value.Length == 0)
        {
            return null;
        }

        var text = Encoding.UTF8.GetString(entry.Value).Replace("\0", string.Empty, StringComparison.Ordinal).Trim();
        return text.Length == 0 ? null : text;
    }

    private static uint? UIntValue(
        IReadOnlyDictionary<ushort, IfdEntry>? ifd,
        ushort tag,
        bool littleEndian)
    {
        if (ifd is null || !ifd.TryGetValue(tag, out var entry) || entry.Count < 1)
        {
            return null;
        }

        return entry.Type switch
        {
            TypeByte when entry.Value.Length >= 1 => entry.Value[0],
            TypeShort when entry.Value.Length >= 2 => ReadUInt16(entry.Value, littleEndian),
            TypeLong when entry.Value.Length >= 4 => ReadUInt32(entry.Value, littleEndian),
            _ => null,
        };
    }

    private static (uint Numerator, uint Denominator)? RationalValue(
        IReadOnlyDictionary<ushort, IfdEntry>? ifd,
        ushort tag,
        bool littleEndian)
    {
        if (ifd is null
            || !ifd.TryGetValue(tag, out var entry)
            || entry.Type != TypeRational
            || entry.Count < 1
            || entry.Value.Length < 8)
        {
            return null;
        }

        var numerator = ReadUInt32(entry.Value.AsSpan(0, 4), littleEndian);
        var denominator = ReadUInt32(entry.Value.AsSpan(4, 4), littleEndian);
        return denominator == 0 ? null : (numerator, denominator);
    }

    private static (int Numerator, int Denominator)? SignedRationalValue(
        IReadOnlyDictionary<ushort, IfdEntry>? ifd,
        ushort tag,
        bool littleEndian)
    {
        if (ifd is null
            || !ifd.TryGetValue(tag, out var entry)
            || entry.Type != TypeSRational
            || entry.Count < 1
            || entry.Value.Length < 8)
        {
            return null;
        }

        var numerator = ReadInt32(entry.Value.AsSpan(0, 4), littleEndian);
        var denominator = ReadInt32(entry.Value.AsSpan(4, 4), littleEndian);
        return denominator == 0 ? null : (numerator, denominator);
    }

    private static string? FormatAperture((uint Numerator, uint Denominator)? value)
    {
        if (value is not { } rational)
        {
            return null;
        }

        var fNumber = (double)rational.Numerator / rational.Denominator;
        if (!double.IsFinite(fNumber) || fNumber <= 0)
        {
            return null;
        }

        return "f/" + fNumber.ToString("0.#", CultureInfo.InvariantCulture);
    }

    private static string? FormatShutter((uint Numerator, uint Denominator)? value)
    {
        if (value is not { } rational || rational.Numerator == 0)
        {
            return null;
        }

        var seconds = (double)rational.Numerator / rational.Denominator;
        if (!double.IsFinite(seconds) || seconds <= 0)
        {
            return null;
        }

        if (seconds >= 1)
        {
            return seconds.ToString("0.##", CultureInfo.InvariantCulture) + " s";
        }

        var denominator = Math.Max(1, Math.Round(1 / seconds, MidpointRounding.AwayFromZero));
        return "1/" + denominator.ToString("0", CultureInfo.InvariantCulture) + " s";
    }

    private static string? FormatExposureBias((int Numerator, int Denominator)? value)
    {
        if (value is not { } rational)
        {
            return null;
        }

        var exposureBias = (double)rational.Numerator / rational.Denominator;
        if (!double.IsFinite(exposureBias))
        {
            return null;
        }

        return exposureBias.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture) + " EV";
    }

    private static string? FormatFocalLength(
        (uint Numerator, uint Denominator)? focalLength,
        uint? focalLength35mm)
    {
        string? actual = null;
        if (focalLength is { } rational)
        {
            var millimeters = (double)rational.Numerator / rational.Denominator;
            if (double.IsFinite(millimeters) && millimeters > 0)
            {
                actual = millimeters.ToString("0.##", CultureInfo.InvariantCulture) + " mm";
            }
        }

        var equivalent = focalLength35mm is > 0
            ? focalLength35mm.Value.ToString(CultureInfo.InvariantCulture) + " mm"
            : null;

        return (actual, equivalent) switch
        {
            (not null, not null) => $"{actual}（等效 {equivalent}）",
            (not null, null) => actual,
            (null, not null) => $"等效 {equivalent}",
            _ => null,
        };
    }

    private static string? FormatLocation(
        IReadOnlyDictionary<ushort, IfdEntry>? gps,
        bool littleEndian)
    {
        if (gps is null)
        {
            return null;
        }

        var latitude = Coordinate(gps, TagGpsLatitude, TagGpsLatitudeRef, littleEndian, 90);
        var longitude = Coordinate(gps, TagGpsLongitude, TagGpsLongitudeRef, littleEndian, 180);

        return (latitude, longitude) switch
        {
            (not null, not null) => $"{latitude}, {longitude}",
            (not null, null) => latitude,
            (null, not null) => longitude,
            _ => null,
        };
    }

    private static string? Coordinate(
        IReadOnlyDictionary<ushort, IfdEntry> gps,
        ushort valueTag,
        ushort referenceTag,
        bool littleEndian,
        double maximum)
    {
        var components = Rationals(gps, valueTag, littleEndian);
        if (components is null || components.Count < 3)
        {
            return null;
        }

        var degrees = components[0] + components[1] / 60 + components[2] / 3600;
        if (!double.IsFinite(degrees) || degrees < 0 || degrees > maximum)
        {
            return null;
        }

        var hemisphere = Ascii(gps, referenceTag)?.ToUpperInvariant() switch
        {
            "N" or "S" or "E" or "W" => Ascii(gps, referenceTag)!.ToUpperInvariant(),
            _ => null,
        };

        var text = degrees.ToString("0.000000", CultureInfo.InvariantCulture);
        return hemisphere is null ? text + "°" : $"{text}°{hemisphere}";
    }

    private static List<double>? Rationals(
        IReadOnlyDictionary<ushort, IfdEntry> gps,
        ushort tag,
        bool littleEndian)
    {
        if (!gps.TryGetValue(tag, out var entry)
            || entry.Type != TypeRational
            || entry.Count < 3
            || entry.Value.Length < entry.Count * 8L)
        {
            return null;
        }

        var count = (int)entry.Count;
        var values = new List<double>(count);
        for (var index = 0; index < count; index++)
        {
            var offset = index * 8;
            var numerator = ReadUInt32(entry.Value.AsSpan(offset, 4), littleEndian);
            var denominator = ReadUInt32(entry.Value.AsSpan(offset + 4, 4), littleEndian);
            if (denominator == 0)
            {
                return null;
            }

            values.Add((double)numerator / denominator);
        }

        return values;
    }

    private static string? NormalizeDateTime(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var text = raw.Trim();
        if (text.Length >= 19 && text[4] == ':' && text[7] == ':')
        {
            return text[..4] + "-" + text[5..7] + "-" + text[8..];
        }

        return text;
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> bytes, bool littleEndian) =>
        littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(bytes)
            : BinaryPrimitives.ReadUInt16BigEndian(bytes);

    private static uint ReadUInt32(ReadOnlySpan<byte> bytes, bool littleEndian) =>
        littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(bytes)
            : BinaryPrimitives.ReadUInt32BigEndian(bytes);

    private static int ReadInt32(ReadOnlySpan<byte> bytes, bool littleEndian) =>
        littleEndian
            ? BinaryPrimitives.ReadInt32LittleEndian(bytes)
            : BinaryPrimitives.ReadInt32BigEndian(bytes);

    private static bool ReadAt(Stream stream, long offset, Span<byte> destination)
    {
        if (offset < 0 || destination.IsEmpty)
        {
            return destination.IsEmpty;
        }

        try
        {
            stream.Position = offset;
            var total = 0;
            while (total < destination.Length)
            {
                var read = stream.Read(destination[total..]);
                if (read <= 0)
                {
                    return false;
                }

                total += read;
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private readonly record struct IfdEntry(ushort Type, uint Count, byte[] Value);

    private interface ITiffSource
    {
        long Length { get; }

        bool TryRead(long offset, Span<byte> destination);
    }

    private sealed class MemoryTiffSource(byte[] data, int baseOffset = 0) : ITiffSource
    {
        public long Length => data.Length - baseOffset;

        public bool TryRead(long offset, Span<byte> destination)
        {
            if (offset < 0 || offset + destination.Length > Length)
            {
                return false;
            }

            data.AsSpan(baseOffset + (int)offset, destination.Length).CopyTo(destination);
            return true;
        }
    }

    private sealed class StreamTiffSource(Stream stream, long length) : ITiffSource
    {
        public long Length => length;

        public bool TryRead(long offset, Span<byte> destination)
        {
            if (offset < 0 || offset > length - destination.Length)
            {
                return false;
            }

            return ReadAt(stream, offset, destination);
        }
    }
}
