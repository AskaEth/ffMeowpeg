using FfMeowpeg.Core.Diagnostics;

namespace FfMeowpeg.Core.Tests.Diagnostics;

public sealed class FfmpegFailureMessageTests
{
    private const string NvencStderr = "[h264_nvenc @ 0x1] Cannot load nvcuda.dll\nConversion failed!";

    [Fact]
    public void Compose_AppendsLogPathAfterTranslatedMessage()
    {
        var logPath = Path.Combine("C:", "Users", "me", "AppData", "Local", "YeiJ", "ffMeowpeg", "logs", "jobs", "20261210-135055-12345678-clip.log");
        var root = Path.Combine("C:", "Users", "me", "AppData", "Local");

        var message = FfmpegFailureMessage.Compose(1, NvencStderr, logPath, root);

        Assert.Contains("NVIDIA 驱动库加载失败", message);
        Assert.Contains("安装或更新 NVIDIA 驱动", message);
        Assert.Contains("完整日志：", message);
        Assert.Contains("%LOCALAPPDATA%", message);
        Assert.Contains(Path.GetFileName(logPath), message);
    }

    [Fact]
    public void Compose_WithoutLogKeepsExistingTranslatedText()
    {
        var message = FfmpegFailureMessage.Compose(1, NvencStderr, logPath: null);

        Assert.Contains("NVIDIA 驱动库加载失败", message);
        Assert.Contains("原始输出：Cannot load nvcuda.dll", message);
        Assert.DoesNotContain("完整日志：", message);
    }

    [Fact]
    public void Compose_ShortensPathAndCapsTotalLength()
    {
        var logPath = Path.Combine(
            Path.GetTempPath(),
            new string('x', 400),
            "job.log");

        var message = FfmpegFailureMessage.Compose(1, NvencStderr, logPath, localAppDataRoot: null, maxLength: 180);

        Assert.True(message.Length <= 180);
        Assert.Contains("完整日志：", message);
        Assert.Contains(Path.GetFileName(logPath), message);
    }

    [Fact]
    public void ComposeSuggestion_UsesSuggestionAndLogPathWithoutRepeatingTitle()
    {
        var info = FfmpegErrorTranslator.Default.Translate(1, NvencStderr);
        var logPath = Path.Combine("C:", "Users", "me", "AppData", "Local", "YeiJ", "ffMeowpeg", "logs", "jobs", "job.log");

        var body = FfmpegFailureMessage.ComposeSuggestion(info, logPath, Path.Combine("C:", "Users", "me", "AppData", "Local"));

        Assert.Contains("安装或更新 NVIDIA 驱动", body);
        Assert.Contains("完整日志：", body);
        Assert.DoesNotContain("NVIDIA 驱动库加载失败", body);
        Assert.DoesNotContain("Cannot load nvcuda.dll", body);
    }

    [Fact]
    public void ComposeSuggestion_WithoutLogFallsBackToRawTail()
    {
        var info = FfmpegErrorTranslator.Default.Translate(1, NvencStderr);

        var body = FfmpegFailureMessage.ComposeSuggestion(info, logPath: null);

        Assert.Contains("NVIDIA 驱动库加载失败", body);
        Assert.Contains("Cannot load nvcuda.dll", body);
    }

    [Fact]
    public void ShortenPath_UsesEllipsisPlusFileNameWhenPathIsTooLong()
    {
        var path = Path.Combine(Path.GetTempPath(), new string('y', 300), "log-file.log");

        var shortened = FfmpegFailureMessage.ShortenPath(path, localAppDataRoot: null, maxLength: 80);

        Assert.True(shortened.Length <= 80);
        Assert.Contains(Path.GetFileName(path), shortened);
        Assert.Contains("…", shortened);
    }
}
