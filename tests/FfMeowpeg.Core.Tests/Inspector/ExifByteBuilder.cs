using System.Buffers.Binary;
using System.Text;

namespace FfMeowpeg.Core.Tests.Inspector;

/// <summary>
/// Builds minimal TIFF/EXIF byte sequences in memory so the reader tests never depend on a sample file.
/// A test states the tags it needs; the builder lays out IFD0, the ExifIFD, the GPS IFD and their
/// out-of-line values.
/// </summary>
internal sealed class TiffBuilder
{
    private readonly bool littleEndian;
    private readonly List<Entry> ifd0 = [];
    private readonly List<Entry> exif = [];
    private readonly List<Entry> gps = [];

    public TiffBuilder(bool littleEndian)
    {
        this.littleEndian = littleEndian;
    }

    public TiffBuilder AddIfd0Ascii(ushort tag, string value)
    {
        var bytes = AsciiBytes(value);
        return Add(ifd0, tag, 2, (uint)bytes.Length, bytes);
    }

    public TiffBuilder AddIfd0Short(ushort tag, ushort value) =>
        Add(ifd0, tag, 3, 1, UInt16Bytes(value));

    public TiffBuilder AddExifAscii(ushort tag, string value)
    {
        var bytes = AsciiBytes(value);
        return Add(exif, tag, 2, (uint)bytes.Length, bytes);
    }

    public TiffBuilder AddExifShort(ushort tag, ushort value) =>
        Add(exif, tag, 3, 1, UInt16Bytes(value));

    public TiffBuilder AddExifRational(ushort tag, uint numerator, uint denominator) =>
        Add(exif, tag, 5, 1, RationalBytes(numerator, denominator));

    public TiffBuilder AddExifSignedRational(ushort tag, int numerator, int denominator) =>
        Add(exif, tag, 10, 1, SignedRationalBytes(numerator, denominator));

    public TiffBuilder AddGpsAscii(ushort tag, string value)
    {
        var bytes = AsciiBytes(value);
        return Add(gps, tag, 2, (uint)bytes.Length, bytes);
    }

    public TiffBuilder AddGpsRational(ushort tag, uint numerator, uint denominator) =>
        Add(gps, tag, 5, 1, RationalBytes(numerator, denominator));

    public TiffBuilder AddGpsRationals(ushort tag, params (uint Numerator, uint Denominator)[] values)
    {
        var bytes = new List<byte>();
        foreach (var value in values)
        {
            bytes.AddRange(RationalBytes(value.Numerator, value.Denominator));
        }

        return Add(gps, tag, 5, (uint)values.Length, bytes.ToArray());
    }

    public byte[] Build()
    {
        var ifd0Entries = new List<Entry>(ifd0);

        var ifd0Size = 2 + (ifd0Entries.Count + (exif.Count > 0 ? 1 : 0) + (gps.Count > 0 ? 1 : 0)) * 12 + 4;
        var exifOffset = 8 + ifd0Size;
        var exifSize = exif.Count > 0 ? 2 + exif.Count * 12 + 4 : 0;
        var gpsOffset = exifOffset + exifSize;
        var gpsSize = gps.Count > 0 ? 2 + gps.Count * 12 + 4 : 0;
        var dataStart = 8 + ifd0Size + exifSize + gpsSize;

        if (exif.Count > 0)
        {
            ifd0Entries.Add(new Entry(0x8769, 4, 1, UInt32Bytes((uint)exifOffset)));
        }

        if (gps.Count > 0)
        {
            ifd0Entries.Add(new Entry(0x8825, 4, 1, UInt32Bytes((uint)gpsOffset)));
        }

        var output = new List<byte>();
        var data = new List<byte>();

        output.AddRange(littleEndian ? new byte[] { 0x49, 0x49 } : new byte[] { 0x4D, 0x4D });
        AppendUInt16(output, 42);
        AppendUInt32(output, 8);

        WriteIfd(output, data, ifd0Entries, dataStart);
        if (exif.Count > 0)
        {
            WriteIfd(output, data, exif, dataStart);
        }

        if (gps.Count > 0)
        {
            WriteIfd(output, data, gps, dataStart);
        }

        output.AddRange(data);
        return output.ToArray();
    }

    private TiffBuilder Add(List<Entry> ifd, ushort tag, ushort type, uint count, byte[] value)
    {
        ifd.Add(new Entry(tag, type, count, value));
        return this;
    }

    private void WriteIfd(List<byte> output, List<byte> data, List<Entry> entries, int dataStart)
    {
        AppendUInt16(output, (ushort)entries.Count);
        foreach (var entry in entries)
        {
            AppendUInt16(output, entry.Tag);
            AppendUInt16(output, entry.Type);
            AppendUInt32(output, entry.Count);

            if (entry.Value.Length <= 4)
            {
                var field = new byte[4];
                entry.Value.CopyTo(field, 0);
                output.AddRange(field);
            }
            else
            {
                AppendUInt32(output, (uint)(dataStart + data.Count));
                data.AddRange(entry.Value);
            }
        }

        AppendUInt32(output, 0);
    }

    private static byte[] AsciiBytes(string value) => Encoding.ASCII.GetBytes(value + "\0");

    private byte[] UInt16Bytes(ushort value)
    {
        var bytes = new byte[2];
        if (littleEndian)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        }
        else
        {
            BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        }

        return bytes;
    }

    private byte[] UInt32Bytes(uint value)
    {
        var bytes = new byte[4];
        if (littleEndian)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        }

        return bytes;
    }

    private byte[] RationalBytes(uint numerator, uint denominator) =>
        [.. UInt32Bytes(numerator), .. UInt32Bytes(denominator)];

    private byte[] SignedRationalBytes(int numerator, int denominator)
    {
        var bytes = new byte[8];
        if (littleEndian)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0, 4), numerator);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4, 4), denominator);
        }
        else
        {
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(0, 4), numerator);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(4, 4), denominator);
        }

        return bytes;
    }

    private void AppendUInt16(List<byte> output, ushort value) => output.AddRange(UInt16Bytes(value));

    private void AppendUInt32(List<byte> output, uint value) => output.AddRange(UInt32Bytes(value));

    private readonly record struct Entry(ushort Tag, ushort Type, uint Count, byte[] Value);
}

internal static class ExifImageBytes
{
    public static byte[] Jpeg(byte[] tiff, bool withExifPrefix = true, bool withApp0 = true)
    {
        var payload = new List<byte>();
        if (withExifPrefix)
        {
            payload.AddRange("Exif\0\0"u8.ToArray());
        }

        payload.AddRange(tiff);

        var output = new List<byte> { 0xFF, 0xD8 };
        if (withApp0)
        {
            output.AddRange(
            [
                0xFF, 0xE0, 0x00, 0x10,
                0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
            ]);
        }

        output.AddRange([0xFF, 0xE1, (byte)((payload.Count + 2) >> 8), (byte)(payload.Count + 2)]);
        output.AddRange(payload);
        output.AddRange([0xFF, 0xD9]);
        return output.ToArray();
    }

    public static byte[] Png(byte[] tiff, bool withExifPrefix = true)
    {
        var payload = new List<byte>();
        if (withExifPrefix)
        {
            payload.AddRange("Exif\0\0"u8.ToArray());
        }

        payload.AddRange(tiff);

        var output = new List<byte>
        {
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            (byte)(payload.Count >> 24), (byte)(payload.Count >> 16),
            (byte)(payload.Count >> 8), (byte)payload.Count,
        };
        output.AddRange("eXIf"u8.ToArray());
        output.AddRange(payload);
        output.AddRange([0x00, 0x00, 0x00, 0x00]);
        output.AddRange([0x00, 0x00, 0x00, 0x00]);
        output.AddRange("IEND"u8.ToArray());
        output.AddRange([0xAE, 0x42, 0x60, 0x82]);
        return output.ToArray();
    }
}
