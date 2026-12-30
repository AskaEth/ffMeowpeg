using System.Buffers.Binary;
using FfMeowpeg.Core.Image;

namespace FfMeowpeg.Core.Tests.Image;

public sealed class ImageMetadataStripperTests
{
    [Fact]
    public void StripPng_RemovesExifAndTextChunksButKeepsStructure()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "meta.png");
            File.WriteAllBytes(
                path,
                BuildPng(
                    ("IHDR", BuildIhdr()),
                    ("pHYs", new byte[9]),
                    ("eXIf", new byte[] { 0x49, 0x49, 0x2A, 0x00 }),
                    ("tEXt", "Comment\0secret"u8.ToArray()),
                    ("IDAT", new byte[] { 0x78, 0x9C, 0x03 }),
                    ("IEND", [])));

            Assert.True(ImageMetadataStripper.StripPng(path));

            var types = ImageMetadataStripper.ReadPngChunkTypes(path);
            Assert.DoesNotContain("eXIf", types);
            Assert.DoesNotContain("tEXt", types);
            Assert.Contains("IHDR", types);
            Assert.Contains("pHYs", types);
            Assert.Contains("IDAT", types);
            Assert.Contains("IEND", types);
            Assert.False(ImageMetadataStripper.StripPng(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StripPng_ExifOnlyKeepsTextChunks()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "orientation.png");
            File.WriteAllBytes(
                path,
                BuildPng(
                    ("IHDR", BuildIhdr()),
                    ("eXIf", new byte[] { 0x49, 0x49, 0x2A, 0x00 }),
                    ("tEXt", "Comment\0keep me"u8.ToArray()),
                    ("IDAT", new byte[] { 0x78, 0x9C, 0x03 }),
                    ("IEND", [])));

            Assert.True(ImageMetadataStripper.StripPng(path, PngMetadataStripMode.ExifOnly));

            var types = ImageMetadataStripper.ReadPngChunkTypes(path);
            Assert.DoesNotContain("eXIf", types);
            Assert.Contains("tEXt", types);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StripPng_AllRemovesTextChunksToo()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "clear.png");
            File.WriteAllBytes(
                path,
                BuildPng(
                    ("IHDR", BuildIhdr()),
                    ("eXIf", new byte[] { 0x49, 0x49, 0x2A, 0x00 }),
                    ("tEXt", "Comment\0secret"u8.ToArray()),
                    ("zTXt", "Comment\0\0"u8.ToArray()),
                    ("IDAT", new byte[] { 0x78, 0x9C, 0x03 }),
                    ("IEND", [])));

            Assert.True(ImageMetadataStripper.StripPng(path, PngMetadataStripMode.All));

            var types = ImageMetadataStripper.ReadPngChunkTypes(path);
            Assert.DoesNotContain("eXIf", types);
            Assert.DoesNotContain("tEXt", types);
            Assert.DoesNotContain("zTXt", types);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StripPngSequence_StripsEveryMatchingFrame()
    {
        var directory = CreateTempDirectory();
        try
        {
            for (var index = 1; index <= 3; index++)
            {
                File.WriteAllBytes(
                    Path.Combine(directory, $"f_{index:00000}.png"),
                    BuildPng(
                        ("IHDR", BuildIhdr()),
                        ("eXIf", new byte[] { 0x49, 0x49, 0x2A, 0x00 }),
                        ("IDAT", new byte[] { 0x78, 0x9C, 0x03 }),
                        ("IEND", [])));
            }

            var pattern = Path.Combine(directory, "f_%05d.png");
            Assert.Equal(3, ImageMetadataStripper.StripPngSequence(pattern, PngMetadataStripMode.All));

            for (var index = 1; index <= 3; index++)
            {
                var types = ImageMetadataStripper.ReadPngChunkTypes(
                    Path.Combine(directory, $"f_{index:00000}.png"));
                Assert.DoesNotContain("eXIf", types);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StripPng_RejectsNonPngInput()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "not.png");
            File.WriteAllText(path, "not a png");

            Assert.Throws<InvalidDataException>(() => ImageMetadataStripper.StripPng(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ffmeowpeg-strip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static byte[] BuildIhdr()
    {
        var data = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0, 4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4, 4), 1);
        data[8] = 8;
        data[9] = 6;
        return data;
    }

    private static byte[] BuildPng(params (string Type, byte[] Data)[] chunks)
    {
        using var stream = new MemoryStream();
        stream.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        foreach (var (type, data) in chunks)
        {
            var length = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
            stream.Write(length);
            stream.Write(System.Text.Encoding.ASCII.GetBytes(type));
            stream.Write(data);
            stream.Write(new byte[4]);
        }

        return stream.ToArray();
    }
}
