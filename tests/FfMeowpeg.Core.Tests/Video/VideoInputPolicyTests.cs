using FfMeowpeg.Core.Video;

namespace FfMeowpeg.Core.Tests.Video;

public sealed class VideoInputPolicyTests
{
    [Theory]
    [InlineData("capture.MP4")]
    [InlineData("侧录.RMVB")]
    [InlineData("disc.VOB")]
    [InlineData("take.HEVC")]
    [InlineData("stream.m4s")]
    [InlineData("camera.unknown")]
    [InlineData("no-extension")]
    public void DirectAndFolderImportsProbeUnfamiliarVideoFiles(string path)
    {
        Assert.True(VideoInputPolicy.ShouldProbe(path, fromFolder: false));
        Assert.True(VideoInputPolicy.ShouldProbe(path, fromFolder: true));
    }

    [Theory]
    [InlineData("album.MP3")]
    [InlineData("cover.JpG")]
    [InlineData("subtitles.srt")]
    [InlineData("info.txt")]
    public void ExplicitSelectionOverridesFolderExclusions(string path)
    {
        Assert.True(VideoInputPolicy.ShouldProbe(path, fromFolder: false));
        Assert.False(VideoInputPolicy.ShouldProbe(path, fromFolder: true));
    }

    [Fact]
    public void MissingLocalPathIsNotPassedToFfprobe()
    {
        Assert.False(VideoInputPolicy.ShouldProbe(" ", fromFolder: false));
        Assert.False(VideoInputPolicy.ShouldProbe("", fromFolder: true));
    }
}
