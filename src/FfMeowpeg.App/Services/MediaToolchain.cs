using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Encoders;
using FfMeowpeg.Core.Jobs;
using FfMeowpeg.Core.Media;

namespace FfMeowpeg.App.Services;

/// <summary>
/// Resolves the ffmpeg and ffprobe executables from settings. An empty setting means the copies shipped
/// next to the application; a configured value may be the executable itself or the folder holding it.
/// </summary>
public sealed class MediaToolchain
{
    private const string FfmpegFileName = "ffmpeg.exe";
    private const string FfprobeFileName = "ffprobe.exe";

    private readonly ISettingsService settings;

    public MediaToolchain(ISettingsService settings)
    {
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <summary>
    /// Shared failure-log sink. It lives under <c>%LOCALAPPDATA%</c>, never next to the executables,
    /// because an installed app directory is read-only.
    /// </summary>
    public JobLogSink JobLogs { get; } = new();

    /// <summary>Absolute or command-line path passed to <c>ProcessStartInfo.FileName</c> for encoding.</summary>
    public string FfmpegExecutable
    {
        get
        {
            var configured = Normalize(settings.Current.FfmpegPath);
            if (configured.Length == 0)
            {
                return Path.Combine(AppContext.BaseDirectory, FfmpegFileName);
            }

            return IsFolder(configured) ? Path.Combine(configured, FfmpegFileName) : configured;
        }
    }

    /// <summary>ffprobe next to the resolved ffmpeg; a bare command name keeps its bare counterpart.</summary>
    public string FfprobeExecutable => FfprobePathFor(FfmpegExecutable);

    /// <summary>Resolves the ffprobe sibling of an ffmpeg path, so a queue snapshot and its probe agree.</summary>
    public static string FfprobePathFor(string ffmpegExecutable)
    {
        var directory = Path.GetDirectoryName(ffmpegExecutable);
        return string.IsNullOrEmpty(directory)
            ? FfprobeFileName
            : Path.Combine(directory, FfprobeFileName);
    }

    /// <summary>Diagnostic message when the effective ffmpeg executable is missing, otherwise <c>null</c>.</summary>
    public string? GetFfmpegProblem() => DescribeFfmpegProblem(FfmpegExecutable);

    /// <summary>Diagnostic message for an explicit ffmpeg path, used when applying a queue snapshot.</summary>
    public static string? DescribeFfmpegProblem(string executable) =>
        DescribeProblem(executable, FfmpegFileName);

    /// <summary>Diagnostic message when the effective ffprobe executable is missing, otherwise <c>null</c>.</summary>
    public string? GetFfprobeProblem() => DescribeProblem(FfprobeExecutable, FfprobeFileName);

    public static string? DescribeProblem(string executable, string fileName)
    {
        if (!HasDirectoryPart(executable))
        {
            // A bare command name is resolved through PATH and cannot be verified here.
            return null;
        }

        return File.Exists(executable)
            ? null
            : $"未找到 {fileName}：{executable}。请在设置页指定 ffmpeg.exe 的路径，或把 ffmpeg.exe 放到应用目录。";
    }

    private static bool IsFolder(string path) =>
        Directory.Exists(path)
        || path.EndsWith(Path.DirectorySeparatorChar)
        || path.EndsWith(Path.AltDirectorySeparatorChar);

    private static bool HasDirectoryPart(string path) =>
        Path.IsPathRooted(path)
        || path.Contains(Path.DirectorySeparatorChar)
        || path.Contains(Path.AltDirectorySeparatorChar);

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim().Trim('"').Trim();
        return trimmed.Length == 0 ? string.Empty : Environment.ExpandEnvironmentVariables(trimmed);
    }
}

/// <summary>
/// Adapts <see cref="FfprobeMediaProbe"/> to the currently configured toolchain, so a changed ffmpeg
/// path is picked up by the next probe instead of requiring a rebuild of the service graph.
/// </summary>
public sealed class SettingsMediaProbe : IMediaProbe
{
    private readonly IProcessRunner runner;
    private readonly MediaToolchain toolchain;

    public SettingsMediaProbe(IProcessRunner runner, MediaToolchain toolchain)
    {
        this.runner = runner ?? throw new ArgumentNullException(nameof(runner));
        this.toolchain = toolchain ?? throw new ArgumentNullException(nameof(toolchain));
    }

    public Task<MediaInfo> ProbeAsync(string path, CancellationToken cancellationToken = default) =>
        new FfprobeMediaProbe(runner, toolchain.FfprobeExecutable).ProbeAsync(path, cancellationToken);
}

/// <summary>
/// Adapts <see cref="FfmpegEncoderCatalog"/> to the currently configured ffmpeg path and keeps one
/// catalog instance per path so its in-memory cache survives repeated lookups.
/// </summary>
public sealed class SettingsEncoderCatalog : IEncoderCatalog
{
    private readonly IProcessRunner runner;
    private readonly MediaToolchain toolchain;
    private readonly object gate = new();
    private FfmpegEncoderCatalog? catalog;
    private string? catalogPath;

    public SettingsEncoderCatalog(IProcessRunner runner, MediaToolchain toolchain)
    {
        this.runner = runner ?? throw new ArgumentNullException(nameof(runner));
        this.toolchain = toolchain ?? throw new ArgumentNullException(nameof(toolchain));
    }

    public Task<EncoderCatalog> GetCatalogAsync(bool refresh = false, CancellationToken cancellationToken = default)
    {
        FfmpegEncoderCatalog current;
        lock (gate)
        {
            var path = toolchain.FfmpegExecutable;
            if (catalog is null || !string.Equals(catalogPath, path, StringComparison.OrdinalIgnoreCase))
            {
                catalog = new FfmpegEncoderCatalog(runner, path);
                catalogPath = path;
            }

            current = catalog;
        }

        return current.GetCatalogAsync(refresh, cancellationToken);
    }
}
