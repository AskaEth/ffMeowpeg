using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Diagnostics;
using FfMeowpeg.Core.Jobs;

namespace FfMeowpeg.Core.Tests.Jobs;

public sealed class JobFailureReportTests
{
    private const string NvencStderr =
        "[h264_nvenc @ 0x000001f0] Cannot load nvcuda.dll\n"
        + "Conversion failed!";

    [Fact]
    public void DescribeProcessFailure_UsesTranslatorAndLogInsteadOfRawStderr()
    {
        using var directory = new TempDirectory();
        var sink = new JobLogSink(new JobLogOptions { Directory = directory.Combine("logs") });
        var result = new ProcessRunResult(1, "frame=1\n", NvencStderr, TimeSpan.Zero);

        var presentation = JobFailureReport.DescribeProcessFailure(
            result,
            Guid.NewGuid(),
            directory.Combine("clip.mp4"),
            directory.Combine("frames_%05d.png"),
            "ffmpeg.exe",
            ["-i", "clip.mp4", "frames_%05d.png"],
            DateTimeOffset.UtcNow.AddSeconds(-1),
            "拆帧失败",
            sink);

        Assert.Equal("NVIDIA 驱动库加载失败", presentation.Title);
        Assert.Contains("安装或更新 NVIDIA 驱动", presentation.Message);
        Assert.Contains("完整日志：", presentation.Message);
        Assert.DoesNotContain("Cannot load nvcuda.dll", presentation.Message);
        Assert.DoesNotContain("Conversion failed", presentation.Message);
        Assert.True(presentation.Message.Length <= FfmpegFailureMessage.DefaultMaxLength);

        Assert.NotNull(presentation.Log);
        var content = File.ReadAllText(presentation.Log!.Path);
        Assert.Contains("Cannot load nvcuda.dll", content);
        Assert.Contains("frame=1", content);
        Assert.Contains("frames_%05d.png", content);
    }

    [Fact]
    public void DescribeProcessFailure_WithoutLogFallsBackToExistingCopy()
    {
        var result = new ProcessRunResult(1, string.Empty, NvencStderr, TimeSpan.Zero);

        var presentation = JobFailureReport.DescribeProcessFailure(
            result,
            Guid.NewGuid(),
            "clip.mp4",
            "clip.mkv",
            "ffmpeg",
            ["-i", "clip.mp4", "clip.mkv"],
            DateTimeOffset.UtcNow,
            "合成失败",
            logSink: null);

        Assert.Equal("NVIDIA 驱动库加载失败", presentation.Title);
        Assert.Contains("Cannot load nvcuda.dll", presentation.Message);
        Assert.Null(presentation.Log);
    }

    [Fact]
    public void DescribeProcessFailure_LongLogPathKeepsMessageReadable()
    {
        using var directory = new TempDirectory();
        var logDirectory = Path.Combine(directory.Combine(new string('d', 120)), "logs");
        var sink = new JobLogSink(new JobLogOptions { Directory = logDirectory });
        var result = new ProcessRunResult(1, string.Empty, NvencStderr, TimeSpan.Zero);

        var presentation = JobFailureReport.DescribeProcessFailure(
            result,
            Guid.NewGuid(),
            directory.Combine("clip.mp4"),
            directory.Combine("clip.mkv"),
            "ffmpeg",
            ["-i", "clip.mp4", "clip.mkv"],
            DateTimeOffset.UtcNow,
            "合成失败",
            sink);

        Assert.Contains("完整日志：", presentation.Message);
        Assert.True(presentation.Message.Length <= FfmpegFailureMessage.DefaultMaxLength);
        Assert.Contains(Path.GetFileName(presentation.Log!.Path), presentation.Message);
    }
}
