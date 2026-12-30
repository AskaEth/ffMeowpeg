using System.Text;
using FfMeowpeg.Core.Jobs;
using FfMeowpeg.Core.Tests.Jobs;

namespace FfMeowpeg.Core.Tests.Inspector;

public sealed class ProbeLogTests
{
    [Fact]
    public void TryWrite_PlacesThePrefixBeforeTheTimestampAndKeepsTheCustomState()
    {
        using var directory = new TempDirectory();
        var sink = new JobLogSink(new JobLogOptions { Directory = directory.Combine("logs") });

        var result = sink.TryWrite(
            new JobLogContext
            {
                JobId = Guid.Parse("12345678-9abc-def0-1234-56789abcdef0"),
                InputPath = directory.Combine("still.jpg"),
                Executable = "C:\\tools\\ffprobe.exe",
                Arguments = ["-v", "error", "-print_format", "json", "-i", "still.jpg"],
                ExitCode = 0,
                StartedAt = DateTimeOffset.UtcNow.AddSeconds(-1),
                FinishedAt = DateTimeOffset.UtcNow,
                StandardOutput = "{ \"format\": {} }",
                StandardError = "stream 0: partial file",
            },
            "probe-",
            "parsed with diagnostics",
            "ffprobe");

        Assert.NotNull(result);
        Assert.Matches(@"^probe-\d{8}-\d{6}-12345678-still\.log$", Path.GetFileName(result!.Path));

        var content = File.ReadAllText(result.Path);
        Assert.Contains("state: parsed with diagnostics", content);
        Assert.Contains("ffprobe: C:\\tools\\ffprobe.exe", content);
        Assert.Contains("argv (6):", content);
        Assert.Contains("[4] -i", content);
        Assert.Contains("{ \"format\": {} }", content);
        Assert.Contains("stream 0: partial file", content);
    }

    [Fact]
    public void TryWrite_SanitizesUnsafePrefixCharacters()
    {
        using var directory = new TempDirectory();
        var sink = new JobLogSink(new JobLogOptions { Directory = directory.Combine("logs") });

        var result = sink.TryWrite(CreateContext(directory), "probe\n-", null);

        Assert.NotNull(result);
        Assert.StartsWith("probe-", Path.GetFileName(result!.Path));
        Assert.DoesNotContain("\n", Path.GetFileName(result.Path), StringComparison.Ordinal);
        Assert.Contains("state: failed", File.ReadAllText(result.Path));
    }

    [Fact]
    public void TryWrite_KeepsChineseArgumentsAndStdoutReadableAcrossTheUtf8Log()
    {
        // M41: the sink writes UTF-8; once ProcessRunner decodes the child as UTF-8 too, the log
        // reads back as the same Chinese text instead of the GBK mojibake of UTF-8 bytes.
        using var directory = new TempDirectory();
        var sink = new JobLogSink(new JobLogOptions { Directory = directory.Combine("logs") });
        var input = Path.Combine(directory.Root, "视频资料", "天港2026", "C2137.MP4");
        const string stdout = """{ "format": { "filename": "X:\\视频资料\\天港2026\\C2137.MP4" } }""";

        var result = sink.TryWrite(
            new JobLogContext
            {
                JobId = Guid.NewGuid(),
                InputPath = input,
                Executable = "ffprobe",
                Arguments = ["-i", input],
                ExitCode = 0,
                StartedAt = DateTimeOffset.UtcNow.AddSeconds(-1),
                FinishedAt = DateTimeOffset.UtcNow,
                StandardOutput = stdout,
                StandardError = string.Empty,
            },
            "probe-",
            "parsed with diagnostics",
            "ffprobe");

        Assert.NotNull(result);
        var bytes = File.ReadAllBytes(result!.Path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

        var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
            .GetString(bytes);
        Assert.Contains(input, text, StringComparison.Ordinal);
        Assert.Contains(stdout, text, StringComparison.Ordinal);
        Assert.False(text.Contains('\uFFFD'));
    }

    private static JobLogContext CreateContext(TempDirectory directory) => new()
    {
        JobId = Guid.NewGuid(),
        InputPath = directory.Combine("clip.mp4"),
        Executable = "ffprobe",
        Arguments = ["-i", "clip.mp4"],
        ExitCode = 1,
        StartedAt = DateTimeOffset.UtcNow.AddSeconds(-1),
        FinishedAt = DateTimeOffset.UtcNow,
        StandardOutput = string.Empty,
        StandardError = "moov atom not found",
    };
}
