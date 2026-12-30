using System.Diagnostics;

namespace FfMeowpeg.Core.Tests.Tooling;

/// <summary>Location of the real ffmpeg/ffprobe pair and the version line each binary reports.</summary>
public sealed record TestToolchain(
    string FfmpegPath,
    string FfprobePath,
    string VersionLine,
    string FfprobeVersionLine,
    int? MajorVersion)
{
    public bool IsFfmpeg9OrNewer => MajorVersion is >= 9;

    public string Describe() =>
        $"ffmpeg={FfmpegPath} [{VersionLine}] | ffprobe={FfprobePath} [{FfprobeVersionLine}]";
}

/// <summary>
/// Shared locator for the integration tests that shell out to a real ffmpeg/ffprobe.
/// </summary>
/// <remarks>
/// <para>
/// Lookup order: <c>FFMPEG_PATH</c>/<c>FFPROBE_PATH</c>, then the repository tool drop
/// (<c>.tools/ffmpeg/bin</c>, then <c>.tools/ffmpeg-9-survey/**/bin</c>, then
/// <c>.tools/ffmpeg-survey/**/bin</c>), then <c>PATH</c>.
/// </para>
/// <para>
/// The tool drop deliberately comes before <c>PATH</c>: the build machine carries an unrelated
/// ffmpeg 8.1.1 on <c>PATH</c> while the application ships the pinned 9.1 build from
/// <c>.tools/ffmpeg</c>. A test that silently ran the older binary would prove nothing about the
/// shipped one, so this order is what keeps the integration suite honest.
/// </para>
/// </remarks>
public static class TestToolLocator
{
    public const string MissingToolchainSkip =
        "未找到 ffmpeg/ffprobe：请设置 FFMPEG_PATH/FFPROBE_PATH、准备仓库 .tools/ffmpeg/bin，或把两者加入 PATH。";

    public const string MissingFfprobeSkip =
        "未找到 ffprobe：请设置 FFPROBE_PATH、准备仓库 .tools/ffmpeg/bin，或把 ffprobe 加入 PATH。";

    private static readonly Lazy<TestToolchain?> PairCached =
        new(LocatePair, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<string?> FfprobeCached =
        new(LocateFfprobeOnly, LazyThreadSafetyMode.ExecutionAndPublication);

    private static string FfmpegFileName => OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";

    private static string FfprobeFileName => OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";

    public static TestToolchain? Find() => PairCached.Value;

    public static TestToolchain Require() =>
        Find() ?? throw new InvalidOperationException(MissingToolchainSkip);

    /// <summary>The ffprobe half alone, for tests that only probe.</summary>
    public static string? FindFfprobe() => FfprobeCached.Value;

    /// <summary>One line naming the binaries and the version in use, for the test output.</summary>
    public static string Describe()
    {
        if (Find() is { } tools)
        {
            return tools.Describe();
        }

        var ffprobe = FindFfprobe();
        return ffprobe is null
            ? "ffmpeg/ffprobe 未找到。"
            : $"ffprobe={ffprobe} [{ReadVersion(ffprobe).VersionLine}]（未找到 ffmpeg）。";
    }

    /// <summary>Reads the first <c>-version</c> line and the numeric major version it starts with.</summary>
    public static (string VersionLine, int? MajorVersion) ReadVersion(string executable)
    {
        try
        {
            var startInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add("-version");

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return ("(版本未知)", null);
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(20_000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // The version string is diagnostic only; a stuck probe must not stall discovery.
                }

                return ("(版本未知)", null);
            }

            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                return ("(版本未知)", null);
            }

            var line = FirstLine(stdoutTask.GetAwaiter().GetResult())
                ?? FirstLine(stderrTask.GetAwaiter().GetResult());
            return line is null ? ("(版本未知)", null) : (line, ParseMajorVersion(line));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return ("(版本未知)", null);
        }
    }

    /// <summary>
    /// Parses the major version out of a line such as
    /// <c>ffmpeg version 9.1 Copyright (c) 2000-2025 the FFmpeg developers</c>. A version without a
    /// dot (nightly <c>N-118824-g...</c> builds) yields <c>null</c>: it cannot be proven to be 9.x.
    /// </summary>
    public static int? ParseMajorVersion(string versionLine)
    {
        const string prefix = "ffmpeg version ";
        if (!versionLine.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var rest = versionLine.AsSpan(prefix.Length).TrimStart();
        if (!rest.IsEmpty && (rest[0] == 'n' || rest[0] == 'N') && (rest.Length < 2 || rest[1] != '-'))
        {
            rest = rest[1..];
        }

        var digits = 0;
        while (digits < rest.Length && char.IsAsciiDigit(rest[digits]))
        {
            digits++;
        }

        // The dot distinguishes "9.1" from the "N-118824-g" nightly form.
        if (digits == 0 || digits >= rest.Length || rest[digits] != '.')
        {
            return null;
        }

        return int.TryParse(rest[..digits], out var major) ? major : null;
    }

    private static TestToolchain? LocatePair()
    {
        var ffmpeg = LocateFfmpeg();
        var ffprobe = LocateFfprobe(ffmpeg);
        if (ffmpeg is null || ffprobe is null)
        {
            return null;
        }

        var (versionLine, majorVersion) = ReadVersion(ffmpeg);
        var (ffprobeVersionLine, _) = ReadVersion(ffprobe);
        return new TestToolchain(ffmpeg, ffprobe, versionLine, ffprobeVersionLine, majorVersion);
    }

    private static string? LocateFfprobeOnly() => LocateFfprobe(LocateFfmpeg());

    private static string? LocateFfmpeg()
    {
        var configured = ResolveConfigured("FFMPEG_PATH", FfmpegFileName);
        if (configured is not null)
        {
            return configured;
        }

        foreach (var root in CandidateRoots())
        {
            var pinned = Path.Combine(root, ".tools", "ffmpeg", "bin", FfmpegFileName);
            if (File.Exists(pinned))
            {
                return pinned;
            }

            if (FindInSurveyDrop(Path.Combine(root, ".tools", "ffmpeg-9-survey"), FfmpegFileName) is { } survey)
            {
                return survey;
            }

            if (FindInSurveyDrop(Path.Combine(root, ".tools", "ffmpeg-survey"), FfmpegFileName) is { } olderSurvey)
            {
                return olderSurvey;
            }
        }

        return FindOnPath(FfmpegFileName);
    }

    private static string? LocateFfprobe(string? ffmpeg)
    {
        var configured = ResolveConfigured("FFPROBE_PATH", FfprobeFileName);
        if (configured is not null)
        {
            return configured;
        }

        // Keep the pair together: the ffprobe next to the resolved ffmpeg belongs to the same build.
        if (ffmpeg is not null && Path.GetDirectoryName(ffmpeg) is { Length: > 0 } directory)
        {
            var sibling = Path.Combine(directory, FfprobeFileName);
            if (File.Exists(sibling))
            {
                return sibling;
            }
        }

        foreach (var root in CandidateRoots())
        {
            var pinned = Path.Combine(root, ".tools", "ffmpeg", "bin", FfprobeFileName);
            if (File.Exists(pinned))
            {
                return pinned;
            }

            if (FindInSurveyDrop(Path.Combine(root, ".tools", "ffmpeg-9-survey"), FfprobeFileName) is { } survey)
            {
                return survey;
            }

            if (FindInSurveyDrop(Path.Combine(root, ".tools", "ffmpeg-survey"), FfprobeFileName) is { } olderSurvey)
            {
                return olderSurvey;
            }
        }

        return FindOnPath(FfprobeFileName);
    }

    private static string? ResolveConfigured(string variable, string fileName)
    {
        var configured = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(configured))
        {
            return null;
        }

        var trimmed = configured.Trim().Trim('"');
        if (File.Exists(trimmed))
        {
            return trimmed;
        }

        if (Directory.Exists(trimmed))
        {
            var candidate = Path.Combine(trimmed, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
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

    private static string? FindInSurveyDrop(string surveyRoot, string fileName)
    {
        if (!Directory.Exists(surveyRoot))
        {
            return null;
        }

        try
        {
            return Directory
                .EnumerateFiles(surveyRoot, fileName, SearchOption.AllDirectories)
                .FirstOrDefault();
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

    private static string? FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();
}
