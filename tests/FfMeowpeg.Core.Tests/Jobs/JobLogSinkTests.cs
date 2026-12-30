using FfMeowpeg.Core.Jobs;

namespace FfMeowpeg.Core.Tests.Jobs;

public sealed class JobLogSinkTests
{
    private static readonly Guid JobId = Guid.Parse("12345678-9abc-def0-1234-56789abcdef0");

    [Fact]
    public void TryWrite_WritesHeaderAndCompleteStreams()
    {
        using var directory = new TempDirectory();
        var finishedAt = new DateTimeOffset(2026, 12, 10, 13, 50, 55, TimeSpan.FromHours(8));
        var sink = CreateSink(directory, finishedAt);

        var result = sink.TryWrite(new JobLogContext
        {
            JobId = JobId,
            InputPath = directory.Combine("clip.mp4"),
            OutputPath = directory.Combine("clip.mkv"),
            Executable = "C:\\tools\\ffmpeg.exe",
            Arguments = ["-i", "clip.mp4", "-c:v", "libx264", "clip.mkv"],
            WorkingDirectory = "C:\\work",
            ExitCode = 1,
            StartedAt = finishedAt.AddSeconds(-2.5),
            FinishedAt = finishedAt,
            StandardOutput = "frame=1\r\nframe=2\r\nframe=3",
            StandardError = "[h264_nvenc @ 0x000001f0] Cannot load nvcuda.dll\r\nConversion failed!\n",
        });

        Assert.NotNull(result);
        Assert.False(result!.Truncated);
        Assert.Matches(@"^\d{8}-\d{6}-12345678-clip\.log$", Path.GetFileName(result.Path));

        var content = File.ReadAllText(result.Path);
        Assert.Contains("job id: " + JobId, content);
        Assert.Contains("exit code: 1", content);
        Assert.Contains("ffmpeg: C:\\tools\\ffmpeg.exe", content);
        Assert.Contains("working directory: C:\\work", content);
        Assert.Contains("input: " + directory.Combine("clip.mp4"), content);
        Assert.Contains("output: " + directory.Combine("clip.mkv"), content);
        Assert.Contains("argv (5):", content);
        Assert.Contains("[0] -i", content);
        Assert.Contains("[4] clip.mkv", content);
        Assert.Contains("stdout (25 chars):", content);
        Assert.Contains("frame=1\r\nframe=2\r\nframe=3", content);
        Assert.Contains("stderr (", content);
        Assert.Contains("Cannot load nvcuda.dll", content);
        Assert.Contains("Conversion failed!", content);
    }

    [Fact]
    public void TryWrite_CreatesMissingLogDirectory()
    {
        using var directory = new TempDirectory();
        var logDirectory = Path.Combine(directory.Combine("nested"), "logs");
        var sink = new JobLogSink(new JobLogOptions { Directory = logDirectory });

        var result = sink.TryWrite(CreateContext(directory.Combine("input.mp4")));

        Assert.NotNull(result);
        Assert.True(Directory.Exists(logDirectory));
        Assert.True(File.Exists(result!.Path));
    }

    [Fact]
    public void TryWrite_UniqueNamesDoNotCollide()
    {
        using var directory = new TempDirectory();
        var sink = CreateSink(directory, DateTimeOffset.UtcNow);
        var context = CreateContext(directory.Combine("same.mp4"));

        var first = sink.TryWrite(context);
        var second = sink.TryWrite(context);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first!.Path, second!.Path);
        Assert.Equal(2, Directory.GetFiles(sink.Directory, "*.log").Length);
        Assert.EndsWith("-2.log", Path.GetFileName(second.Path));
    }

    [Fact]
    public void TryWrite_SanitizesInputFileName()
    {
        using var directory = new TempDirectory();
        var sink = CreateSink(directory, DateTimeOffset.UtcNow);

        var result = sink.TryWrite(CreateContext(directory.Combine("bad\nname.mp4")));

        Assert.NotNull(result);
        var fileName = Path.GetFileName(result!.Path);
        Assert.Contains("bad_name", fileName);
        Assert.False(fileName.Contains('\n'));
        Assert.False(fileName.Contains('\r'));
    }

    [Fact]
    public void Cleanup_DeletesLogsOlderThanMaxAge()
    {
        using var directory = new TempDirectory();
        var now = DateTimeOffset.UtcNow;
        var sink = new JobLogSink(
            new JobLogOptions { Directory = directory.Combine("logs"), MaxAge = TimeSpan.FromDays(1) },
            new FakeTimeProvider(now));
        System.IO.Directory.CreateDirectory(sink.Directory);
        var expired = new List<string>();
        foreach (var index in Enumerable.Range(0, 3))
        {
            var path = Path.Combine(sink.Directory, $"expired-{index}.log");
            File.WriteAllText(path, "old");
            File.SetLastWriteTimeUtc(path, now.UtcDateTime.AddDays(-2));
            expired.Add(path);
        }

        var result = sink.TryWrite(CreateContext(directory.Combine("fresh.mp4")));

        Assert.NotNull(result);
        Assert.True(File.Exists(result!.Path));
        Assert.All(expired, path => Assert.False(File.Exists(path)));
    }

    [Fact]
    public void Cleanup_KeepsNewestLogsWithinFileCap()
    {
        using var directory = new TempDirectory();
        var now = DateTimeOffset.UtcNow;
        var sink = new JobLogSink(
            new JobLogOptions { Directory = directory.Combine("logs"), MaxFiles = 3, MaxAge = TimeSpan.FromDays(14) },
            new FakeTimeProvider(now));
        System.IO.Directory.CreateDirectory(sink.Directory);
        var old = new List<string>();
        foreach (var index in Enumerable.Range(0, 5))
        {
            var path = Path.Combine(sink.Directory, $"old-{index}.log");
            File.WriteAllText(path, "old");
            File.SetLastWriteTimeUtc(path, now.UtcDateTime.AddMinutes(-(10 - index)));
            old.Add(path);
        }

        var result = sink.TryWrite(CreateContext(directory.Combine("fresh.mp4")));

        Assert.NotNull(result);
        var logs = System.IO.Directory.GetFiles(sink.Directory, "*.log");
        Assert.Equal(3, logs.Length);
        Assert.True(File.Exists(result!.Path));
        Assert.True(File.Exists(old[4]));
        Assert.True(File.Exists(old[3]));
        Assert.False(File.Exists(old[0]));
        Assert.False(File.Exists(old[1]));
        Assert.False(File.Exists(old[2]));
    }

    [Fact]
    public void TryWrite_TruncatesOversizedPayloadAndMarksIt()
    {
        using var directory = new TempDirectory();
        var sink = new JobLogSink(
            new JobLogOptions { Directory = directory.Combine("logs"), MaxBytes = 3000 },
            new FakeTimeProvider(DateTimeOffset.UtcNow));

        var result = sink.TryWrite(new JobLogContext
        {
            JobId = JobId,
            InputPath = directory.Combine("huge.mp4"),
            Executable = "ffmpeg",
            Arguments = ["-i", "huge.mp4", "huge.mkv"],
            ExitCode = 1,
            StartedAt = DateTimeOffset.UtcNow.AddSeconds(-1),
            FinishedAt = DateTimeOffset.UtcNow,
            StandardOutput = new string('o', 1500),
            StandardError = new string('e', 5000),
        });

        Assert.NotNull(result);
        Assert.True(result!.Truncated);
        var content = File.ReadAllText(result.Path);
        Assert.Contains("[truncated]", content);
        Assert.True(new FileInfo(result.Path).Length <= 3000);

        var marker = content.IndexOf("[truncated]", StringComparison.Ordinal);
        Assert.True(marker > 0);
        Assert.Contains("stderr (", content);
        Assert.Contains("eee", content);
    }

    [Fact]
    public void TryWrite_ReturnsNullWhenDirectoryCannotBeCreated()
    {
        using var directory = new TempDirectory();
        var blocker = directory.Combine("logs-is-a-file");
        File.WriteAllText(blocker, "not a directory");
        var sink = new JobLogSink(new JobLogOptions { Directory = blocker });

        var result = sink.TryWrite(CreateContext(directory.Combine("input.mp4")));

        Assert.Null(result);
        Assert.True(File.Exists(blocker));
    }

    private static JobLogSink CreateSink(TempDirectory directory, DateTimeOffset now) =>
        new(
            new JobLogOptions { Directory = directory.Combine("logs") },
            new FakeTimeProvider(now));

    private static JobLogContext CreateContext(string inputPath) => new()
    {
        JobId = JobId,
        InputPath = inputPath,
        Executable = "ffmpeg",
        Arguments = ["-i", inputPath, "out.mp4"],
        ExitCode = 1,
        StartedAt = DateTimeOffset.UtcNow.AddSeconds(-3),
        FinishedAt = DateTimeOffset.UtcNow,
        StandardOutput = "stdout line",
        StandardError = "stderr line",
    };
}
