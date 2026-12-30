using System.Text;
using System.Text.Json;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Diagnostics;
using FfMeowpeg.Core.Execution;
using FfMeowpeg.Core.Inspector;
using FfMeowpeg.Core.Jobs;
using FfMeowpeg.Core.Tests.Jobs;
using FfMeowpeg.Core.Tests.Tooling;
using Xunit.Abstractions;

namespace FfMeowpeg.Core.Tests.Inspector;

public sealed class FfprobeInspectionIntegrationTests
{
    public FfprobeInspectionIntegrationTests(ITestOutputHelper output) =>
        output.WriteLine(TestToolLocator.Describe());

    [FfprobeFact]
    public async Task InspectAsync_ProbesRealSubtitleFileWithFfprobe()
    {
        var ffprobe = FfprobeLocator.Find()!;
        var path = Path.Combine(Path.GetTempPath(), $"ffmeowpeg-m19-{Guid.NewGuid():N}.srt");
        await File.WriteAllTextAsync(
            path,
            "1\n00:00:00,000 --> 00:00:02,000\nhello world\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        try
        {
            var service = new FfprobeInspectionService(new ProcessRunner(), ffprobe);

            var result = await service.InspectAsync(path);

            Assert.Equal("srt", result.Format.FormatName);
            var stream = Assert.Single(result.Streams);
            Assert.Equal(MediaStreamKind.Subtitle, stream.Kind);
            Assert.Equal("subrip", stream.CodecName);
            Assert.Equal("$", result.BuildJsonTree().Root.Name);
            Assert.False(string.IsNullOrWhiteSpace(result.RawJson));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [FfprobeFact]
    public async Task InspectAsync_ParsesUtf8JsonForAFileUnderAChinesePath()
    {
        // Regression for M41: with the console code page (936) decoding ffprobe's UTF-8 output, a
        // Chinese directory name turned into mojibake and a misread JSON escape made
        // JsonDocument.Parse fail even though ffprobe exited 0 with a complete document.
        var ffprobe = FfprobeLocator.Find()!;
        using var directory = new TempDirectory();
        var folder = directory.Combine("视频资料");
        System.IO.Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "天港2026-示例-C2137.srt");
        await File.WriteAllTextAsync(
            path,
            "1\n00:00:00,000 --> 00:00:02,000\n你好，世界\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var service = new FfprobeInspectionService(new ProcessRunner(), ffprobe);

        var result = await service.InspectAsync(path);

        Assert.Equal("srt", result.Format.FormatName);
        Assert.False(result.RawJson.Contains('\uFFFD'));
        using var document = JsonDocument.Parse(result.RawJson);
        Assert.Equal(
            path,
            document.RootElement.GetProperty("format").GetProperty("filename").GetString());
        Assert.Contains("天港2026-示例-C2137.srt", result.RawJson, StringComparison.Ordinal);

        // Round-trip through the probe log as well: JobLogSink writes UTF-8, so the argv and
        // filename the user reads in probe-*.log must be the same Chinese text.
        using var logDirectory = new TempDirectory();
        var sink = new JobLogSink(new JobLogOptions { Directory = logDirectory.Combine("logs") });
        string[] arguments =
        [
            "-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_error",
            "-i", path,
        ];
        var probe = await new ProcessRunner().RunAsync(new ProcessRunRequest(ffprobe, arguments));
        var log = FfprobeProbeLog.TryWrite(
            sink,
            path,
            ffprobe,
            arguments,
            probe,
            DateTimeOffset.UtcNow,
            "M41 UTF-8 check");

        Assert.NotNull(log);
        var logText = await File.ReadAllTextAsync(log!.Path);
        Assert.Contains(path, logText, StringComparison.Ordinal);
        Assert.Contains("天港2026-示例-C2137.srt", logText, StringComparison.Ordinal);
        Assert.False(logText.Contains('\uFFFD'));
    }
}
