using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Encoders;

/// <summary>
/// Queries <c>ffmpeg -encoders</c>, <c>-filters</c> and <c>-hwaccels</c> once and keeps the
/// result in memory until a refresh is requested.
/// </summary>
public sealed class FfmpegEncoderCatalog : IEncoderCatalog
{
    private readonly IProcessRunner _runner;
    private readonly string _ffmpegPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private EncoderCatalog? _cached;

    public FfmpegEncoderCatalog(IProcessRunner runner, string ffmpegPath = "ffmpeg")
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpegPath);
        _ffmpegPath = ffmpegPath;
    }

    public async Task<EncoderCatalog> GetCatalogAsync(bool refresh = false, CancellationToken cancellationToken = default)
    {
        if (!refresh && Volatile.Read(ref _cached) is { } cached)
        {
            return cached;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!refresh && _cached is { } current)
            {
                return current;
            }

            var encoders = await RunAsync(["-hide_banner", "-encoders"], "encoders", cancellationToken).ConfigureAwait(false);
            var filters = await RunAsync(["-hide_banner", "-filters"], "filters", cancellationToken).ConfigureAwait(false);
            var hardware = await RunAsync(["-hide_banner", "-hwaccels"], "hardware accelerations", cancellationToken).ConfigureAwait(false);

            var catalog = new EncoderCatalog(
                FfmpegCatalogParser.ParseEncoders(encoders),
                FfmpegCatalogParser.ParseFilters(filters),
                FfmpegCatalogParser.ParseHardwareAccelerations(hardware));

            Volatile.Write(ref _cached, catalog);
            return catalog;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string> RunAsync(string[] arguments, string label, CancellationToken cancellationToken)
    {
        var result = await _runner
            .RunAsync(new ProcessRunRequest(_ffmpegPath, arguments), progress: null, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (result.WasCanceled)
        {
            throw new OperationCanceledException($"Reading ffmpeg {label} was canceled.", cancellationToken);
        }

        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"ffmpeg could not report its {label} (exit code {result.ExitCode}): {FirstLine(result.StandardError)}");
        }

        return result.StandardOutput;
    }

    private static string FirstLine(string text)
    {
        var end = text.IndexOfAny(['\r', '\n']);
        return (end < 0 ? text : text[..end]).Trim();
    }
}
