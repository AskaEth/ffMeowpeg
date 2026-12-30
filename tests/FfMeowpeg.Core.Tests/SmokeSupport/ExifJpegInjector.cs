using System.Buffers.Binary;

namespace FfMeowpeg.Core.Tests.SmokeSupport;

/// <summary>
/// Prepends a minimal EXIF APP1 segment to a JPEG: orientation 6 in IFD0 and a GPS IFD reachable through the
/// GPSInfo pointer. ffmpeg carries that EXIF into the PNG <c>eXIf</c> chunk, which gives the strip case
/// something real to remove.
/// </summary>
internal static class ExifJpegInjector
{
    private static readonly byte[] ExifMarker = [0x45, 0x78, 0x69, 0x66, 0x00, 0x00];

    private const ushort OrientationTag = 0x0112;
    private const ushort GpsInfoTag = 0x8825;
    private const ushort GpsLatitudeRefTag = 0x0001;
    private const ushort GpsLatitudeTag = 0x0002;

    private const int Ifd0Offset = 8;
    private const int GpsIfdOffset = 38;
    private const int GpsLatitudeOffset = 68;
    private const int PayloadLength = 92;

    public static void InjectGpsExif(string jpegPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jpegPath);
        var image = File.ReadAllBytes(jpegPath);
        if (image.Length < 2 || image[0] != 0xFF || image[1] != 0xD8)
        {
            throw new InvalidDataException($"不是 JPEG 文件：{jpegPath}");
        }

        var payload = BuildTiffPayload();
        var segmentLength = 2 + ExifMarker.Length + payload.Length;
        var segment = new byte[2 + segmentLength];
        segment[0] = 0xFF;
        segment[1] = 0xE1;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2, 2), (ushort)segmentLength);
        ExifMarker.CopyTo(segment, 4);
        payload.CopyTo(segment, 4 + ExifMarker.Length);

        using var output = new MemoryStream(image.Length + segment.Length);
        output.Write(image, 0, 2);
        output.Write(segment);
        output.Write(image, 2, image.Length - 2);
        File.WriteAllBytes(jpegPath, output.ToArray());
    }

    /// <summary>Reads the injected JPEG back and reports whether IFD0 points at a GPS IFD.</summary>
    public static bool HasGpsInfo(string jpegPath)
    {
        var bytes = File.ReadAllBytes(jpegPath);
        var exif = FindExifPayload(bytes);
        if (exif is null || exif.Length < 8)
        {
            return false;
        }

        var littleEndian = exif[0] == (byte)'I' && exif[1] == (byte)'I';
        if (!littleEndian && !(exif[0] == (byte)'M' && exif[1] == (byte)'M'))
        {
            return false;
        }

        var ifdOffset = (int)ReadUInt32(exif, 4, littleEndian);
        if (ifdOffset < 8 || ifdOffset + 2 > exif.Length)
        {
            return false;
        }

        var entries = ReadUInt16(exif, ifdOffset, littleEndian);
        for (var index = 0; index < entries; index++)
        {
            var entry = ifdOffset + 2 + (index * 12);
            if (entry + 12 > exif.Length)
            {
                return false;
            }

            if (ReadUInt16(exif, entry, littleEndian) == GpsInfoTag)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Little-endian TIFF header, IFD0 (orientation + GPSInfo pointer) and one GPS IFD with a latitude
    /// reference and three rationals. The GPS latitude sits after both IFDs, so its offset is stable.
    /// </summary>
    private static byte[] BuildTiffPayload()
    {
        var tiff = new byte[PayloadLength];
        tiff[0] = (byte)'I';
        tiff[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(2, 2), 42);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4, 4), Ifd0Offset);

        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(Ifd0Offset, 2), 2);
        WriteEntry(tiff, Ifd0Offset + 2, OrientationTag, type: 3, count: 1, value: 6);
        WriteEntry(tiff, Ifd0Offset + 14, GpsInfoTag, type: 4, count: 1, value: GpsIfdOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(Ifd0Offset + 26, 4), 0);

        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(GpsIfdOffset, 2), 2);
        // "N\0" fits in the four-byte value field, so the reference needs no extra storage.
        WriteEntry(tiff, GpsIfdOffset + 2, GpsLatitudeRefTag, type: 2, count: 2, value: 0x0000_004E);
        WriteEntry(tiff, GpsIfdOffset + 14, GpsLatitudeTag, type: 5, count: 3, value: GpsLatitudeOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(GpsIfdOffset + 26, 4), 0);

        WriteRational(tiff, GpsLatitudeOffset, 31, 1);
        WriteRational(tiff, GpsLatitudeOffset + 8, 13, 1);
        WriteRational(tiff, GpsLatitudeOffset + 16, 30, 1);
        return tiff;
    }

    private static byte[]? FindExifPayload(byte[] jpeg)
    {
        for (var index = 2; index + ExifMarker.Length <= jpeg.Length; index++)
        {
            if (jpeg[index] != ExifMarker[0]
                || !jpeg.AsSpan(index, ExifMarker.Length).SequenceEqual(ExifMarker))
            {
                continue;
            }

            return jpeg[(index + ExifMarker.Length)..];
        }

        return null;
    }

    private static void WriteEntry(byte[] tiff, int offset, ushort tag, ushort type, uint count, uint value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(offset, 2), tag);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(offset + 2, 2), type);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(offset + 4, 4), count);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(offset + 8, 4), value);
    }

    private static void WriteRational(byte[] tiff, int offset, uint numerator, uint denominator)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(offset, 4), numerator);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(offset + 4, 4), denominator);
    }

    private static ushort ReadUInt16(byte[] buffer, int offset, bool littleEndian) => littleEndian
        ? BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(offset, 2))
        : BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(offset, 2));

    private static uint ReadUInt32(byte[] buffer, int offset, bool littleEndian) => littleEndian
        ? BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset, 4))
        : BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(offset, 4));
}
