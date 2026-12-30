using System.Buffers.Binary;
using FfMeowpeg.Core.Inspector;

namespace FfMeowpeg.Core.Tests.Inspector;

public sealed class ExifReaderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryRead_JpegApp1_ReadsCameraFieldsInBothByteOrders(bool littleEndian)
    {
        var jpeg = ExifImageBytes.Jpeg(BuildFullCameraTiff(littleEndian).Build());

        var metadata = Assert.IsType<ExifMetadata>(ExifReader.TryRead(jpeg));

        Assert.Equal("TestMake", metadata.Make);
        Assert.Equal("TestCam X1", metadata.Model);
        Assert.Equal("TestLens 24-70", metadata.Lens);
        Assert.Equal("200", metadata.Iso);
        Assert.Equal("f/1.8", metadata.Aperture);
        Assert.Equal("1/125 s", metadata.ShutterSpeed);
        Assert.Equal("-0.67 EV", metadata.ExposureBias);
        Assert.Equal("50 mm（等效 35 mm）", metadata.FocalLength);
        Assert.Equal("2023-05-01 12:34:56", metadata.CapturedAt);
        Assert.Equal("Firmware 2.0", metadata.Software);
        Assert.Equal("31.230278°N, 121.473611°E", metadata.Location);
        Assert.False(metadata.IsEmpty);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryRead_BareTiff_ReadsRationals(bool littleEndian)
    {
        var tiff = new TiffBuilder(littleEndian)
            .AddIfd0Ascii(0x010F, "Sony")
            .AddIfd0Ascii(0x0110, "ILCE-7M3")
            .AddExifRational(0x829A, 2, 1)
            .AddExifRational(0x829D, 28, 10)
            .AddExifRational(0x920A, 240, 10)
            .Build();

        var metadata = Assert.IsType<ExifMetadata>(ExifReader.TryRead(tiff));

        Assert.Equal("Sony", metadata.Make);
        Assert.Equal("ILCE-7M3", metadata.Model);
        Assert.Equal("2 s", metadata.ShutterSpeed);
        Assert.Equal("f/2.8", metadata.Aperture);
        Assert.Equal("24 mm", metadata.FocalLength);
        Assert.Null(metadata.Location);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryRead_PngExifChunk_ReadsFieldsWithAndWithoutExifPrefix(bool withPrefix)
    {
        var tiff = BuildFullCameraTiff(littleEndian: true).Build();
        var png = ExifImageBytes.Png(tiff, withPrefix);

        var metadata = Assert.IsType<ExifMetadata>(ExifReader.TryRead(png));

        Assert.Equal("TestMake", metadata.Make);
        Assert.Equal("f/1.8", metadata.Aperture);
        Assert.Equal("31.230278°N, 121.473611°E", metadata.Location);
    }

    [Fact]
    public void TryRead_MissingFields_LeavesThemNullAndFallsBackToDateTime()
    {
        var tiff = new TiffBuilder(littleEndian: true)
            .AddIfd0Ascii(0x010F, "OnlyMake")
            .AddIfd0Ascii(0x0132, "2018:07:06 05:04:03")
            .Build();

        var metadata = Assert.IsType<ExifMetadata>(ExifReader.TryRead(tiff));

        Assert.Equal("OnlyMake", metadata.Make);
        Assert.Equal("2018-07-06 05:04:03", metadata.CapturedAt);
        Assert.Null(metadata.Model);
        Assert.Null(metadata.Lens);
        Assert.Null(metadata.Iso);
        Assert.Null(metadata.Aperture);
        Assert.Null(metadata.ShutterSpeed);
        Assert.Null(metadata.FocalLength);
        Assert.Null(metadata.Location);
        Assert.Null(metadata.Software);
    }

    [Fact]
    public void TryRead_NoExif_ReturnsNull()
    {
        var jpeg = ExifImageBytes.Jpeg([], withExifPrefix: false);
        Assert.Null(ExifReader.TryRead(jpeg));

        var tiff = new TiffBuilder(littleEndian: true).Build();
        Assert.Null(ExifReader.TryRead(tiff));
    }

    [Fact]
    public void TryRead_CorruptIfdOffset_ReturnsNull()
    {
        var tiff = new TiffBuilder(littleEndian: true).AddIfd0Ascii(0x010F, "Make").Build();
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4, 4), 0x00FF_FFFF);

        Assert.Null(ExifReader.TryRead(tiff));
    }

    [Fact]
    public void TryRead_CorruptEntryValueOffset_SkipsOnlyThatField()
    {
        // IFD0 at 8: Make is inline, Model points past the end of the file.
        var tiff = new List<byte>
        {
            0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00,
            0x02, 0x00,
            0x0F, 0x01, 0x02, 0x00, 0x04, 0x00, 0x00, 0x00, 0x41, 0x62, 0x00, 0x00,
            0x10, 0x01, 0x02, 0x00, 0x10, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0x00,
            0x00, 0x00, 0x00, 0x00,
        };

        var metadata = Assert.IsType<ExifMetadata>(ExifReader.TryRead(tiff.ToArray()));

        Assert.Equal("Ab", metadata.Make);
        Assert.Null(metadata.Model);
    }

    [Fact]
    public void TryRead_TruncatedContainers_ReturnNull()
    {
        var tiff = BuildFullCameraTiff(littleEndian: true).Build();

        Assert.Null(ExifReader.TryRead(tiff.AsSpan(0, 10).ToArray()));
        Assert.Null(ExifReader.TryRead([0xFF, 0xD8, 0xFF, 0xE1, 0x00, 0x20, 0x45]));
        Assert.Null(ExifReader.TryRead(ExifImageBytes.Png(tiff).AsSpan(0, 20).ToArray()));
    }

    [Fact]
    public void TryRead_GarbageEmptyAndBigTiff_ReturnNull()
    {
        Assert.Null(ExifReader.TryRead([]));
        Assert.Null(ExifReader.TryRead("not an image at all"u8));
        Assert.Null(ExifReader.TryRead(new byte[] { 0x49, 0x49, 0x2B, 0x00, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00 }));
    }

    [Fact]
    public void TryReadFile_MissingOrUnreadablePath_ReturnsNull()
    {
        Assert.Null(ExifReader.TryReadFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".jpg")));
        Assert.Null(ExifReader.TryReadFile(string.Empty));
    }

    private static TiffBuilder BuildFullCameraTiff(bool littleEndian) =>
        new TiffBuilder(littleEndian)
            .AddIfd0Ascii(0x010F, "TestMake")
            .AddIfd0Ascii(0x0110, "TestCam X1")
            .AddIfd0Ascii(0x0131, "Firmware 2.0")
            .AddIfd0Ascii(0x0132, "2019:12:31 23:59:59")
            .AddExifRational(0x829A, 1, 125)
            .AddExifRational(0x829D, 18, 10)
            .AddExifSignedRational(0x9204, -2, 3)
            .AddExifShort(0x8827, 200)
            .AddExifRational(0x920A, 500, 10)
            .AddExifShort(0xA405, 35)
            .AddExifAscii(0xA434, "TestLens 24-70")
            .AddExifAscii(0x9003, "2023:05:01 12:34:56")
            .AddGpsAscii(0x0001, "N")
            .AddGpsRationals(0x0002, (31, 1), (13, 1), (49, 1))
            .AddGpsAscii(0x0003, "E")
            .AddGpsRationals(0x0004, (121, 1), (28, 1), (25, 1));
}
