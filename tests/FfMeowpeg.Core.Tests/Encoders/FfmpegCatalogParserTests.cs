using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Encoders;

namespace FfMeowpeg.Core.Tests.Encoders;

public sealed class FfmpegCatalogParserTests
{
    [Fact]
    public void ParseEncoders_ReadsNamesDescriptionsAndKinds()
    {
        var encoders = FfmpegCatalogParser.ParseEncoders(CatalogSamples.Encoders);

        Assert.Equal(
            new[]
            {
                "a64multi", "libx264", "libx265", "libsvtav1", "av1_nvenc", "h264_nvenc", "hevc_nvenc",
                "h264_qsv", "hevc_qsv", "h264_amf", "hevc_amf", "hevc_vaapi", "aac", "libopus",
                "libmp3lame", "srt",
            },
            encoders.Select(encoder => encoder.Name));
        Assert.Equal("a64multi", encoders[0].Name);
        Assert.Equal("Multicolor charset for Commodore 64 (codec a64_multi)", encoders[0].Description);
        Assert.Equal(MediaStreamKind.Video, encoders[0].Kind);

        var aac = Assert.Single(encoders, encoder => encoder.Name == "aac");
        Assert.Equal(MediaStreamKind.Audio, aac.Kind);
        Assert.Equal("AAC (Advanced Audio Coding)", aac.Description);

        var srt = Assert.Single(encoders, encoder => encoder.Name == "srt");
        Assert.Equal(MediaStreamKind.Subtitle, srt.Kind);
        Assert.False(srt.IsHardwareAccelerated);
    }

    [Fact]
    public void ParseEncoders_FlagsHardwareEncodersBySuffix()
    {
        var encoders = FfmpegCatalogParser.ParseEncoders(CatalogSamples.Encoders);

        var hardware = encoders.Where(encoder => encoder.IsHardwareAccelerated).Select(encoder => encoder.Name).ToArray();
        Assert.Equal(
            new[] { "av1_nvenc", "h264_nvenc", "hevc_nvenc", "h264_qsv", "hevc_qsv", "h264_amf", "hevc_amf", "hevc_vaapi" },
            hardware);

        Assert.False(Assert.Single(encoders, encoder => encoder.Name == "libx265").IsHardwareAccelerated);
        Assert.False(Assert.Single(encoders, encoder => encoder.Name == "libsvtav1").IsHardwareAccelerated);
    }

    [Fact]
    public void ParseFilters_ReadsFilterNames()
    {
        var filters = FfmpegCatalogParser.ParseFilters(CatalogSamples.Filters);

        Assert.Equal(
            new[] { "aap", "abench", "acompressor", "adeclick", "acrossover", "afade", "buffersink", "scale", "subtitles", "zscale" },
            filters);
    }

    [Fact]
    public void ParseHardwareAccelerations_ReadsMethods()
    {
        var methods = FfmpegCatalogParser.ParseHardwareAccelerations(CatalogSamples.HardwareAccelerations);

        Assert.Equal(
            new[] { "cuda", "vaapi", "dxva2", "qsv", "d3d11va", "opencl", "vulkan", "d3d12va", "amf" },
            methods);
    }

    [Fact]
    public void Parsers_ReturnEmptyForOutputWithoutTable()
    {
        Assert.Empty(FfmpegCatalogParser.ParseEncoders("Encoders:\n V..... = Video\n"));
        Assert.Empty(FfmpegCatalogParser.ParseFilters("Filters:\n"));
        Assert.Empty(FfmpegCatalogParser.ParseHardwareAccelerations(string.Empty));
    }
}
