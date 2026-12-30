using FfMeowpeg.Core.Image;

namespace FfMeowpeg.Core.Tests.Image;

public sealed class ImageFormatCatalogTests
{
    [Theory]
    [InlineData("jpg", ImageFormat.Jpeg)]
    [InlineData("JPEG", ImageFormat.Jpeg)]
    [InlineData(".png", ImageFormat.Png)]
    [InlineData("webp", ImageFormat.WebP)]
    [InlineData("avif", ImageFormat.Avif)]
    [InlineData("tif", ImageFormat.Tiff)]
    [InlineData("tiff", ImageFormat.Tiff)]
    [InlineData("bmp", ImageFormat.Bmp)]
    [InlineData("gif", ImageFormat.Gif)]
    [InlineData("jxl", ImageFormat.Jxl)]
    public void Resolve_AcceptsEverySupportedIdAndExtension(string value, ImageFormat expected)
    {
        var resolution = ImageFormatCatalog.Resolve(value);

        Assert.True(resolution.IsSupported);
        Assert.Equal(expected, resolution.Format!.Format);
    }

    [Theory]
    [InlineData("heic", "libheif")]
    [InlineData(".heif", "libheif")]
    [InlineData("ico", "ICO")]
    public void Resolve_RejectsHeicAndIcoWithAReason(string value, string reasonFragment)
    {
        var resolution = ImageFormatCatalog.Resolve(value);

        Assert.False(resolution.IsSupported);
        Assert.Null(resolution.Format);
        Assert.NotNull(resolution.Rejection);
        Assert.Contains(reasonFragment, resolution.Rejection!, StringComparison.Ordinal);
    }

    [Fact]
    public void Available_ContainsExactlyTheEightSupportedFormats()
    {
        Assert.Equal(8, ImageFormatCatalog.Available.Count);
        Assert.DoesNotContain(ImageFormatCatalog.Available, item => item.Id is "heic" or "heif" or "ico");
        Assert.All(ImageFormatCatalog.Available, item => Assert.False(item.SupportsProgressive));
    }

    [Fact]
    public void ResolveExtension_UsesTheFileExtension()
    {
        var resolution = ImageFormatCatalog.ResolveExtension(@"C:\Media\photo.WEBP");

        Assert.True(resolution.IsSupported);
        Assert.Equal(ImageFormat.WebP, resolution.Format!.Format);
    }

    [Fact]
    public void MetadataCapabilities_MatchTheEncodersThatActuallyWriteExif()
    {
        var png = ImageFormatCatalog.Get(ImageFormat.Png);
        Assert.True(png.PreservesExif);
        Assert.True(png.CanStripExif);

        var jpeg = ImageFormatCatalog.Get(ImageFormat.Jpeg);
        Assert.False(jpeg.PreservesExif);
        Assert.True(jpeg.CanStripExif);

        var jxl = ImageFormatCatalog.Get(ImageFormat.Jxl);
        Assert.True(jxl.PreservesExif);
        Assert.False(jxl.CanStripExif);

        Assert.All(
            ImageFormatCatalog.Available.Where(item => item.Format is not (ImageFormat.Png or ImageFormat.Jxl)),
            item => Assert.False(item.PreservesExif));
    }

    [Fact]
    public void Rejections_AreExplicitAndReadable()
    {
        Assert.Contains(ImageFormatCatalog.Rejected, item => item.Id == "heic" && item.Reason.Contains("libheif", StringComparison.Ordinal));
        Assert.Contains(ImageFormatCatalog.Rejected, item => item.Id == "ico" && item.Reason.Contains("损坏", StringComparison.Ordinal));
    }
}
