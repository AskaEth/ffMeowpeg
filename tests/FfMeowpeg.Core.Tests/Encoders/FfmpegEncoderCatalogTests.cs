using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Encoders;
using FfMeowpeg.Core.Tests.Execution;

namespace FfMeowpeg.Core.Tests.Encoders;

public sealed class FfmpegEncoderCatalogTests
{
    [Fact]
    public async Task GetCatalogAsync_QueriesFfmpegAndParsesAllTables()
    {
        var runner = CreateRunner(out var commands);
        var source = new FfmpegEncoderCatalog(runner, "ffmpeg.exe");

        var catalog = await source.GetCatalogAsync();

        Assert.Collection(
            commands,
            command => Assert.Equal(new[] { "-hide_banner", "-encoders" }, command.Arguments),
            command => Assert.Equal(new[] { "-hide_banner", "-filters" }, command.Arguments),
            command => Assert.Equal(new[] { "-hide_banner", "-hwaccels" }, command.Arguments));
        Assert.All(commands, command => Assert.Equal("ffmpeg.exe", command.FileName));

        Assert.Equal(
            new[]
            {
                "a64multi", "libx264", "libx265", "libsvtav1", "av1_nvenc", "h264_nvenc", "hevc_nvenc",
                "h264_qsv", "hevc_qsv", "h264_amf", "hevc_amf", "hevc_vaapi", "aac", "libopus",
                "libmp3lame", "srt",
            },
            catalog.Encoders.Select(encoder => encoder.Name));
        Assert.Contains("scale", catalog.Filters);
        Assert.Contains("subtitles", catalog.Filters);
        Assert.Contains("amf", catalog.HardwareAccelerations);
        Assert.Equal(MediaStreamKind.Video, catalog.Encoders[0].Kind);
    }

    [Fact]
    public async Task GetCatalogAsync_CachesUntilRefresh()
    {
        var runner = CreateRunner(out var commands);
        var source = new FfmpegEncoderCatalog(runner);
        var commandNames = new[] { "-encoders", "-filters", "-hwaccels" };

        var first = await source.GetCatalogAsync();
        var second = await source.GetCatalogAsync();
        Assert.Same(first, second);
        Assert.Equal(commandNames, commands.Select(command => command.Arguments[^1]));

        var refreshed = await source.GetCatalogAsync(refresh: true);
        Assert.NotSame(first, refreshed);
        Assert.Equal(commandNames.Concat(commandNames), commands.Select(command => command.Arguments[^1]));
    }

    [Fact]
    public async Task GetCatalogAsync_CoalescesConcurrentLoads()
    {
        var runner = CreateRunner(out var commands);
        var source = new FfmpegEncoderCatalog(runner);

        var catalogs = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => source.GetCatalogAsync()));

        Assert.Equal(
            new[] { "-encoders", "-filters", "-hwaccels" },
            commands.Select(command => command.Arguments[^1]));
        Assert.All(catalogs, catalog => Assert.Same(catalogs[0], catalog));
    }

    [Fact]
    public async Task GetCatalogAsync_ThrowsWhenFfmpegFails()
    {
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(1, string.Empty, "Unknown option: -encoders\nsecond line", TimeSpan.Zero));
        var source = new FfmpegEncoderCatalog(runner);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => source.GetCatalogAsync());

        Assert.Contains("exit code 1", exception.Message);
        Assert.Contains("Unknown option: -encoders", exception.Message);
    }

    [Fact]
    public async Task GetCatalogAsync_HonorsCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var runner = new StubProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var source = new FfmpegEncoderCatalog(runner);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.GetCatalogAsync(cancellationToken: cancellation.Token));
        Assert.Empty(runner.Requests);
    }

    private static StubProcessRunner CreateRunner(out List<ProcessRunRequest> commands)
    {
        var runner = new StubProcessRunner((request, _) =>
        {
            var command = string.Join(' ', request.Arguments);
            var output = command switch
            {
                "-hide_banner -encoders" => CatalogSamples.Encoders,
                "-hide_banner -filters" => CatalogSamples.Filters,
                "-hide_banner -hwaccels" => CatalogSamples.HardwareAccelerations,
                _ => throw new InvalidOperationException($"Unexpected ffmpeg invocation: {command}"),
            };
            return new ProcessRunResult(0, output, string.Empty, TimeSpan.FromMilliseconds(5));
        });
        commands = runner.Requests;
        return runner;
    }
}
