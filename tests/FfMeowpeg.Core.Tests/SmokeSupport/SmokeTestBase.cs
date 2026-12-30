using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Media;
using Xunit.Abstractions;

namespace FfMeowpeg.Core.Tests.SmokeSupport;

/// <summary>
/// Base class for the real-ffmpeg smoke cases: one temporary workspace per test, timed command runs, ffprobe
/// read-back helpers, and a failure message that carries the runtime and the first stderr line.
/// </summary>
public abstract class SmokeTestBase : IDisposable
{
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private SmokeSources? _sources;
    private bool _disposed;

    protected SmokeTestBase(ITestOutputHelper output)
    {
        Output = output ?? throw new ArgumentNullException(nameof(output));
        Tools = SmokeTools.Require();
        Workspace = Directory.CreateTempSubdirectory("ffmeowpeg-smoke-").FullName;
    }

    protected ITestOutputHelper Output { get; }

    protected SmokeToolchain Tools { get; }

    protected string Workspace { get; }

    protected SmokeSources Sources => _sources ??= new SmokeSources(Workspace, RunFfmpegOk);

    protected string WorkspacePath(string fileName) => Path.Combine(Workspace, fileName);

    protected ProcessRunResult RunFfmpeg(string label, IReadOnlyList<string> arguments) =>
        RunCommand(label, Tools.FfmpegPath, arguments);

    protected ProcessRunResult RunFfprobe(string label, IReadOnlyList<string> arguments) =>
        RunCommand(label, Tools.FfprobePath, arguments);

    protected void RunFfmpegOk(string label, IReadOnlyList<string> arguments) =>
        AssertSucceeded(label, RunFfmpeg(label, arguments));

    protected ProcessRunResult RunCommand(string label, string fileName, IReadOnlyList<string> arguments)
    {
        var stopwatch = Stopwatch.StartNew();
        ProcessRunResult result;
        try
        {
            result = SmokeTools.Run(fileName, arguments);
        }
        catch (Exception exception)
        {
            stopwatch.Stop();
            SmokeReport.Record(CaseName(label), stopwatch.Elapsed, "exception", exception.Message);
            throw new InvalidOperationException($"{CaseName(label)} 无法启动 {fileName}：{exception.Message}", exception);
        }

        stopwatch.Stop();
        var outcome = result.WasCanceled
            ? "timeout"
            : result.Succeeded ? "ok" : $"exit {result.ExitCode}";
        SmokeReport.Record(
            CaseName(label),
            stopwatch.Elapsed,
            outcome,
            result.Succeeded ? null : SmokeTools.FirstErrorLine(result));

        Output.WriteLine(
            $"[{stopwatch.Elapsed.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture)}s] "
            + $"{outcome} {SmokeTools.FormatCommand(fileName, arguments)}");
        if (!result.Succeeded && !string.IsNullOrWhiteSpace(result.StandardError))
        {
            Output.WriteLine(result.StandardError.Trim());
        }

        return result;
    }

    protected void AssertSucceeded(string label, ProcessRunResult result)
    {
        if (result.Succeeded)
        {
            return;
        }

        var detail = result.WasCanceled
            ? "命令超时或被取消"
            : $"退出码 {result.ExitCode}，stderr 首行：{SmokeTools.FirstErrorLine(result)}";
        Assert.Fail(
            $"{CaseName(label)} 失败（耗时 "
            + $"{result.Duration.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture)}s）：{detail}");
    }

    /// <summary>Real ffprobe result for the builder's <c>MediaInfo?</c> parameter.</summary>
    protected MediaInfo ProbeMedia(string path) =>
        new FfprobeMediaProbe(SmokeTools.Runner, Tools.FfprobePath)
            .ProbeAsync(path)
            .GetAwaiter()
            .GetResult();

    protected JsonDocument ProbeJson(string label, string path, string showEntries, bool countFrames = false)
    {
        var arguments = new List<string> { "-v", "error" };
        if (countFrames)
        {
            arguments.Add("-count_frames");
        }

        arguments.AddRange(["-show_entries", showEntries, "-of", "json", path]);
        var result = RunFfprobe(label, arguments);
        AssertSucceeded(label, result);
        return JsonDocument.Parse(result.StandardOutput);
    }

    protected string ProbeValue(string label, string path, string showEntries)
    {
        var result = RunFfprobe(
            label,
            ["-v", "error", "-show_entries", showEntries, "-of", "default=nw=1:nk=1", path]);
        AssertSucceeded(label, result);
        return result.StandardOutput.Trim();
    }

    protected static double RequireNumber(JsonElement element, string name)
    {
        var value = FfprobeJson.Number(element, name);
        Assert.True(value.HasValue, $"ffprobe 结果缺少数值字段 {name}：{element.GetRawText()}");
        return value!.Value;
    }

    protected double ProbeSeconds(string label, string path, string showEntries)
    {
        var text = ProbeValue(label, path, showEntries);
        Assert.True(
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            && double.IsFinite(seconds),
            $"{CaseName(label)}：{Path.GetFileName(path)} 的 {showEntries} 不是有效秒数（“{text}”）");
        return seconds;
    }

    protected FileInfo AssertFileNonEmpty(string label, string path)
    {
        var file = new FileInfo(path);
        Assert.True(file.Exists, $"{CaseName(label)}：产物不存在：{path}");
        Assert.True(file.Length > 0, $"{CaseName(label)}：产物为空：{path}");
        return file;
    }

    /// <summary>Asserts the file is non-empty and that ffprobe can read it back as a container.</summary>
    protected void AssertReadable(string label, string path)
    {
        AssertFileNonEmpty(label, path);
        using var document = ProbeJson(label, path, "format=format_name,duration");
        var formatName = FfprobeJson.Text(FfprobeJson.RequireFormat(document), "format_name");
        Assert.False(
            string.IsNullOrWhiteSpace(formatName),
            $"{CaseName(label)}：ffprobe 读不出容器信息：{path}");
    }

    protected void AssertDuration(string label, string path, double expectedSeconds, double tolerance = 0.25)
    {
        var duration = ProbeSeconds(label, path, "format=duration");
        Assert.InRange(duration, expectedSeconds - tolerance, expectedSeconds + tolerance);
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _elapsed.Stop();
        SmokeReport.Record(GetType().Name, _elapsed.Elapsed, "test-total");
        try
        {
            Directory.Delete(Workspace, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Temp files may still be held for a moment after ffmpeg exits; the OS cleans them up.
        }
    }

    private string CaseName(string label) => $"{GetType().Name}.{label}";
}
