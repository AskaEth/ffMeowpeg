using System.Collections.Concurrent;
using System.Text;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Encoders;
using FfMeowpeg.Core.Execution;
using FfMeowpeg.Core.Video;

namespace FfMeowpeg.Core.Tests.SmokeSupport;

/// <summary>Location of the real ffmpeg/ffprobe pair and the version line it reports.</summary>
public sealed record SmokeToolchain(string FfmpegPath, string FfprobePath, string Version);

/// <summary>
/// Locates the real ffmpeg/ffprobe used by the smoke suite and runs short commands against them.
/// </summary>
/// <remarks>
/// <para>
/// Lookup order: <c>FFMPEG_PATH</c>/<c>FFPROBE_PATH</c>, then the repository tool drop
/// (<c>.tools/ffmpeg/bin</c>, then a <c>.tools/ffmpeg-9-survey/**/bin</c> build), then <c>PATH</c>.
/// The tool drop deliberately comes before <c>PATH</c>: the build machine carries an unrelated
/// ffmpeg 8.1.1 on <c>PATH</c> while the application ships the pinned 9.1 build from
/// <c>.tools/ffmpeg</c>, and a smoke test that silently ran the older binary would prove nothing
/// about the shipped one. <c>FFMPEG_PATH</c> still wins when a caller wants a specific build.
/// </para>
/// <para>
/// Commands run through the production <see cref="ProcessRunner"/> so argv reaches ffmpeg exactly the
/// way the queue sends it, and every call has a timeout so a hung encoder fails the case instead of
/// hanging the run.
/// </para>
/// </remarks>
public static class SmokeTools
{
    public const string MissingToolchainSkip =
        "未找到 ffmpeg/ffprobe：请设置 FFMPEG_PATH/FFPROBE_PATH、准备仓库 .tools/ffmpeg/bin，或把两者加入 PATH。";

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(2);

    private static readonly Lazy<SmokeToolchain?> Cached = new(Locate, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly object HardwareGate = new();
    private static readonly ConcurrentDictionary<VideoEncoder, HardwareEncoderProbeResult> HardwareVerdicts = new();

    private static string FfmpegFileName => OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";

    private static string FfprobeFileName => OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";

    public static IProcessRunner Runner { get; } = new ProcessRunner();

    public static SmokeToolchain? Find() => Cached.Value;

    public static SmokeToolchain Require() =>
        Find() ?? throw new InvalidOperationException(MissingToolchainSkip);

    public static ProcessRunResult Run(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan? timeout = null)
    {
        using var cancellation = new CancellationTokenSource(timeout ?? DefaultTimeout);
        return Runner
            .RunAsync(new ProcessRunRequest(fileName, arguments), progress: null, cancellation.Token)
            .GetAwaiter()
            .GetResult();
    }

    /// <summary>First non-empty stderr line; the smoke failure messages quote it verbatim.</summary>
    public static string FirstErrorLine(ProcessRunResult result)
    {
        var line = result.StandardError
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();
        return line ?? "(stderr 为空)";
    }

    public static string FormatCommand(string fileName, IReadOnlyList<string> arguments)
    {
        var builder = new StringBuilder();
        builder.Append(Quote(fileName));
        foreach (var argument in arguments)
        {
            builder.Append(' ').Append(Quote(argument));
        }

        return builder.ToString();
    }

    /// <summary>
    /// One-frame trial encode for a hardware encoder, cached for the whole process. The production
    /// <see cref="HardwareEncoderProbe"/> runs, so the smoke suite proves the same recipe the app uses.
    /// Probes are serialised because two hardware sessions started at once can look like a failure.
    /// </summary>
    public static HardwareEncoderProbeResult ProbeHardware(VideoEncoder encoder)
    {
        lock (HardwareGate)
        {
            return HardwareVerdicts.GetOrAdd(encoder, ProbeHardwareCore);
        }
    }

    private static HardwareEncoderProbeResult ProbeHardwareCore(VideoEncoder encoder)
    {
        try
        {
            var tools = Require();
            return new HardwareEncoderProbe(Runner, tools.FfmpegPath, TimeSpan.FromSeconds(20))
                .ProbeAsync(encoder)
                .GetAwaiter()
                .GetResult();
        }
        catch (Exception exception)
        {
            // A probe that cannot run says nothing about the hardware; the case is a hardware-dependent
            // one, so it is skipped rather than failed.
            return new HardwareEncoderProbeResult(
                encoder,
                IsAvailable: false,
                TenBitAvailable: false,
                "试编码探测未完成：" + exception.Message);
        }
    }

    private static SmokeToolchain? Locate()
    {
        if (ResolveFromEnvironment() is { } configured)
        {
            return Describe(configured);
        }

        foreach (var root in CandidateRoots())
        {
            if (ResolvePair(Path.Combine(root, ".tools", "ffmpeg", "bin")) is { } pinned)
            {
                return Describe(pinned);
            }

            if (ResolveSurveyDrop(Path.Combine(root, ".tools", "ffmpeg-9-survey")) is { } survey)
            {
                return Describe(survey);
            }

            if (ResolveSurveyDrop(Path.Combine(root, ".tools", "ffmpeg-survey")) is { } olderSurvey)
            {
                return Describe(olderSurvey);
            }
        }

        var onPath = FindOnPath(FfmpegFileName);
        if (onPath is not null && ResolvePair(Path.GetDirectoryName(onPath) ?? string.Empty) is { } pathPair)
        {
            return Describe(pathPair);
        }

        return null;
    }

    private static SmokeToolchain Describe((string Ffmpeg, string Ffprobe) pair)
    {
        var version = "(版本未知)";
        try
        {
            var result = Run(pair.Ffmpeg, ["-version"], TimeSpan.FromSeconds(20));
            var line = result.StandardOutput
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault();
            if (result.Succeeded && line is not null)
            {
                version = line;
            }
        }
        catch (Exception)
        {
            // Discovery must never fail over a version string.
        }

        return new SmokeToolchain(pair.Ffmpeg, pair.Ffprobe, version);
    }

    /// <summary>
    /// Walks up from the test binaries (which live in a detached build worktree under
    /// <c>.builds/</c>) to the checkout that holds <c>.tools</c>.
    /// </summary>
    private static IEnumerable<string> CandidateRoots()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var current = new DirectoryInfo(start);
            while (current is not null)
            {
                if (seen.Add(current.FullName))
                {
                    yield return current.FullName;
                }

                current = current.Parent;
            }
        }
    }

    private static (string Ffmpeg, string Ffprobe)? ResolveFromEnvironment()
    {
        var configured = Environment.GetEnvironmentVariable("FFMPEG_PATH");
        if (string.IsNullOrWhiteSpace(configured))
        {
            return null;
        }

        var trimmed = configured.Trim().Trim('"');
        if (Directory.Exists(trimmed))
        {
            return ResolvePair(trimmed);
        }

        if (!File.Exists(trimmed))
        {
            return null;
        }

        var ffprobe = ResolveFfprobe(Path.GetDirectoryName(trimmed) ?? string.Empty);
        return ffprobe is null ? null : (trimmed, ffprobe);
    }

    private static (string Ffmpeg, string Ffprobe)? ResolvePair(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return null;
        }

        var ffmpeg = Path.Combine(directory, FfmpegFileName);
        if (!File.Exists(ffmpeg))
        {
            return null;
        }

        var ffprobe = ResolveFfprobe(directory);
        return ffprobe is null ? null : (ffmpeg, ffprobe);
    }

    private static string? ResolveFfprobe(string ffmpegDirectory)
    {
        var configured = Environment.GetEnvironmentVariable("FFPROBE_PATH");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var trimmed = configured.Trim().Trim('"');
            if (File.Exists(trimmed))
            {
                return trimmed;
            }
        }

        var sibling = Path.Combine(ffmpegDirectory, FfprobeFileName);
        return File.Exists(sibling) ? sibling : FindOnPath(FfprobeFileName);
    }

    private static (string Ffmpeg, string Ffprobe)? ResolveSurveyDrop(string surveyRoot)
    {
        if (!Directory.Exists(surveyRoot))
        {
            return null;
        }

        try
        {
            var ffmpeg = Directory
                .EnumerateFiles(surveyRoot, FfmpegFileName, SearchOption.AllDirectories)
                .FirstOrDefault();
            return ffmpeg is null ? null : ResolvePair(Path.GetDirectoryName(ffmpeg) ?? string.Empty);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? FindOnPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        foreach (var entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = entry.Trim().Trim('"');
            if (directory.Length == 0)
            {
                continue;
            }

            var candidate = Path.Combine(directory, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string Quote(string value) =>
        value.Length > 0 && !value.Any(character => character is ' ' or '\t' or '"')
            ? value
            : '"' + value.Replace("\"", "\\\"") + '"';
}
