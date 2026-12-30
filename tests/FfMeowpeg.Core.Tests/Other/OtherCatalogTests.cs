using FfMeowpeg.Core.Other;

namespace FfMeowpeg.Core.Tests.Other;

public sealed class OtherCatalogTests
{
    [Theory]
    [InlineData(@"C:\Subs\movie.srt", SubtitleFormat.SubRip)]
    [InlineData(@"C:\Subs\movie.ASS", SubtitleFormat.Ass)]
    [InlineData(@"C:\Subs\movie.ssa", SubtitleFormat.Ass)]
    [InlineData(@"C:\Subs\movie.vtt", SubtitleFormat.WebVtt)]
    [InlineData(@"C:\Subs\movie.webvtt", SubtitleFormat.WebVtt)]
    public void TryGetFormat_RecognisesSubtitleExtensions(string path, SubtitleFormat expected)
    {
        Assert.True(SubtitleFormatCatalog.TryGetFormat(path, out var format));
        Assert.Equal(expected, format);
    }

    [Fact]
    public void TryGetFormat_RejectsNonSubtitleFiles()
    {
        Assert.False(SubtitleFormatCatalog.TryGetFormat(@"C:\Media\movie.mkv", out _));
        Assert.False(SubtitleFormatCatalog.TryGetFormat(string.Empty, out _));
    }

    [Theory]
    [InlineData(SubtitleFormat.SubRip, ".srt", "srt")]
    [InlineData(SubtitleFormat.Ass, ".ass", "ass")]
    [InlineData(SubtitleFormat.WebVtt, ".vtt", "webvtt")]
    public void FormatCatalog_MapsFormatToExtensionAndCodec(
        SubtitleFormat format,
        string extension,
        string codec)
    {
        Assert.Equal(extension, SubtitleFormatCatalog.GetExtension(format));
        Assert.Equal(codec, SubtitleFormatCatalog.GetCodec(format));
    }

    [Fact]
    public void FormatCatalog_OnlyMergesTextSubtitlesIntoAContainer()
    {
        Assert.True(SubtitleFormatCatalog.CanMergeIntoContainer(SubtitleFormat.SubRip));
        Assert.True(SubtitleFormatCatalog.CanMergeIntoContainer(SubtitleFormat.Ass));
        Assert.False(SubtitleFormatCatalog.CanMergeIntoContainer(SubtitleFormat.WebVtt));
    }

    [Fact]
    public void TryGetFormat_ReadsBareExtensions()
    {
        Assert.True(SubtitleFormatCatalog.TryGetFormat(".srt", out var format));
        Assert.Equal(SubtitleFormat.SubRip, format);
    }
}
