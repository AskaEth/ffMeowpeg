using FfMeowpeg.Core.Diagnostics;

namespace FfMeowpeg.Core.Tests.Media;

public sealed class ProbeFailureTextTests
{
    [Fact]
    public void DescribeFile_AppendsTheConcreteReasonAndLogPath()
    {
        const string detail = "视频索引缺失，文件没写完：找原始完整文件重新导出；完整日志：%LOCALAPPDATA%\\YeiJ\\…\\probe-…log";

        var text = ProbeFailureText.DescribeFile("clip.mp4", detail);

        Assert.Equal($"clip.mp4：{detail}", text);
        Assert.Contains("完整日志", text);
    }

    [Fact]
    public void DescribeFile_FallsBackToTheGenericReason()
    {
        Assert.Equal("clip.mp4：媒体信息探测失败，无法生成命令。", ProbeFailureText.DescribeFile("clip.mp4", "  "));
    }

    [Fact]
    public void DescribePreview_ShowsTheReasonOnTheNextLine()
    {
        var text = ProbeFailureText.DescribePreview("未找到视频流：这可能是音频文件或容器信息不完整。");

        Assert.StartsWith("媒体探测失败，无法生成预览。", text);
        Assert.Contains(Environment.NewLine + "未找到视频流", text);
    }

    [Fact]
    public void DescribePreview_FallsBackToTheGenericReason()
    {
        Assert.Equal(
            "媒体探测失败，无法生成预览。" + Environment.NewLine + ProbeFailureText.DefaultReason,
            ProbeFailureText.DescribePreview(null));
    }

    [Fact]
    public void ComposeFailure_PutsTheReasonBeforeTheLogPath()
    {
        var text = ProbeFailureText.ComposeFailure(
            exitCode: 1,
            standardError: "moov atom not found\n",
            reason: "stdout is not one JSON object",
            logPath: "/tmp/probe-20261211-000000-12345678-clip.log",
            localAppDataRoot: null);

        Assert.Contains("视频索引缺失", text);
        Assert.True(
            text.IndexOf("stdout is not one JSON object", StringComparison.Ordinal)
            < text.IndexOf("完整日志", StringComparison.Ordinal));
        Assert.Contains(Path.GetFileName("/tmp/probe-20261211-000000-12345678-clip.log"), text);
    }

    [Fact]
    public void ComposeFailure_WithoutALogKeepsTheReasonWithoutTheLogLabel()
    {
        var text = ProbeFailureText.ComposeFailure(0, null, "no JSON output", logPath: null, localAppDataRoot: null);

        Assert.Contains("no JSON output", text);
        // The suggestion text may mention 完整日志 in prose; the log-path suffix must be absent.
        Assert.DoesNotContain("；完整日志：", text);
    }
}
