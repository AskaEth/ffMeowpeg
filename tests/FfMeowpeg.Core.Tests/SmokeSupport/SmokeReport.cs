using System.Globalization;

namespace FfMeowpeg.Core.Tests.SmokeSupport;

/// <summary>
/// Appends one TSV line per executed command to <c>%TEMP%/ffmeowpeg-smoke/smoke-report.tsv</c>, so a run
/// leaves behind the per-case runtime, the outcome and the first stderr line of a failure. The file lives
/// outside the build worktree so it survives the cleanup that follows a remote build, and it is recreated
/// by the first record of each test process.
/// </summary>
internal static class SmokeReport
{
    private static readonly object Gate = new();
    private static bool _started;

    public static string FilePath { get; } = Path.Combine(
        Path.GetTempPath(),
        "ffmeowpeg-smoke",
        "smoke-report.tsv");

    public static void Record(string caseName, TimeSpan elapsed, string outcome, string? detail = null)
    {
        var line = string.Join(
            '\t',
            caseName,
            elapsed.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture),
            outcome,
            Sanitize(detail));

        lock (Gate)
        {
            try
            {
                var directory = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                if (!_started)
                {
                    _started = true;
                    File.WriteAllText(FilePath, "case\tseconds\toutcome\tdetail\n");

                    // Record which build the run exercised; the smoke suite only means something on 9.1.
                    if (SmokeTools.Find() is { } toolchain)
                    {
                        File.AppendAllText(
                            FilePath,
                            "toolchain\t0.000\tinfo\t"
                            + Sanitize($"{toolchain.Version} @ {toolchain.FfmpegPath}")
                            + "\n");
                    }
                }

                File.AppendAllText(FilePath, line + "\n");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Reporting must never fail a smoke case.
            }
        }
    }

    private static string Sanitize(string? detail) =>
        string.IsNullOrWhiteSpace(detail)
            ? string.Empty
            : detail.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
}
