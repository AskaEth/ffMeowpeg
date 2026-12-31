using System.Globalization;
using FfMeowpeg.Core.Audio;
using FfMeowpeg.Core.Tests.SmokeSupport;
using Xunit.Abstractions;

namespace FfMeowpeg.Core.Tests.Smoke;

/// <summary>Real audio jobs: lossless conversion, segment split, two-pass loudness and audio extraction.</summary>
[Collection(SmokeCollection.Name)]
public sealed class AudioSmokeTests : SmokeTestBase
{
    public AudioSmokeTests(ITestOutputHelper output)
        : base(output)
    {
    }

    [SmokeTheory]
    [InlineData(16, 44100, 1)]
    [InlineData(24, 96000, 2)]
    public void Flac_DefaultConversionPreservesEveryPcmSample(int bits, int rate, int channels)
    {
        var format = $"s{bits}le";
        var raw = WorkspacePath("source.pcm");
        var source = WorkspacePath("source.wav");
        var output = WorkspacePath("lossless.flac");
        var decoded = WorkspacePath("decoded.pcm");

        // Deterministic noise with a nonzero low byte detects even a 24→16→24 bit conversion.
        var samples = new byte[2048 * channels * (bits / 8)];
        new Random(42).NextBytes(samples);
        samples[0] |= 1;
        File.WriteAllBytes(raw, samples);
        RunFfmpegOk("wrap-pcm", [
            "-v", "error", "-f", format, "-ar", rate.ToString(CultureInfo.InvariantCulture),
            "-ac", channels.ToString(CultureInfo.InvariantCulture), "-i", raw, "-c:a", "copy", source,
        ]);

        var plan = new AudioJobBuilder().BuildConversion(source, output, new AudioSettings { Format = AudioFormat.Flac });
        foreach (var option in new[] { "-b:a", "-q:a", "-ar", "-ac", "-af", "-filter_complex" })
        {
            Assert.DoesNotContain(option, plan.Arguments);
        }

        RunFfmpegOk("encode-flac", plan.Arguments);
        using var document = ProbeJson("probe-flac", output, "stream=codec_type,codec_name,sample_rate,channels,bits_per_raw_sample");
        var audio = FfprobeJson.RequireStream(document, "audio");
        Assert.Equal("flac", FfprobeJson.Text(audio, "codec_name"));
        Assert.Equal(rate, RequireNumber(audio, "sample_rate"));
        Assert.Equal(channels, RequireNumber(audio, "channels"));
        Assert.Equal(bits, RequireNumber(audio, "bits_per_raw_sample"));

        RunFfmpegOk("decode-flac", ["-v", "error", "-i", output, "-f", format, decoded]);
        Assert.Equal(samples, File.ReadAllBytes(decoded));
    }

    /// <summary>
    /// The segment muxer needs <c>-reset_timestamps 1</c> as an option with a value; the old bare
    /// <c>-reset_timestamps</c> swallowed the output pattern and ffmpeg failed. This case proves the split
    /// really produced three segments and that each one starts at zero (without the option the second and
    /// third segment would start at 2 s and 4 s).
    /// </summary>
    [SmokeFact]
    public void Split_ProducesSegmentsRebasedToZero()
    {
        var source = Sources.Wave(6);
        var directory = WorkspacePath("segments");
        Directory.CreateDirectory(directory);
        var settings = new AudioSettings { Format = AudioFormat.Aac, BitrateKbps = 128 };
        var plan = new AudioJobBuilder().BuildSplit(
            source,
            directory,
            settings,
            [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)]);

        RunFfmpegOk("split", plan.Arguments);

        var wildcard = Path.GetFileName(plan.OutputPath).Replace("%03d", "*", StringComparison.Ordinal);
        var segments = Directory.GetFiles(directory, wildcard)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(3, segments.Length);

        foreach (var segment in segments)
        {
            AssertFileNonEmpty("segment-size", segment);
            var start = ProbeSeconds("segment-start", segment, "format=start_time");
            Assert.True(
                start < 0.25,
                $"{Path.GetFileName(segment)} 的起始时间是 {start.ToString("0.###", CultureInfo.InvariantCulture)}s："
                + "-reset_timestamps 1 未生效（没有该选项时第 2/3 段应从 2s/4s 开始）。");
            Assert.InRange(ProbeSeconds("segment-duration", segment, "format=duration"), 1.8, 2.3);
        }
    }

    [SmokeFact]
    public async Task Loudnorm_TwoPass_MeasuresThenNormalizes()
    {
        var source = Sources.Wave(6);
        var loudness = new AudioLoudnessSettings
        {
            Mode = AudioLoudnessMode.EbuR128,
            Pass = AudioLoudnessPass.TwoPass,
            TargetLoudnessLufs = -16,
        };
        var analyzer = new AudioLoudnessAnalyzer(SmokeTools.Runner, Tools.FfmpegPath);
        var analysis = await analyzer.AnalyzeAsync(source, loudness);

        Assert.False(analysis.FellBackToSinglePass, analysis.Warning);
        Assert.NotNull(analysis.Loudnorm);
        var measurement = analysis.Loudnorm!;

        var output = WorkspacePath("loudnorm.mp3");
        var settings = new AudioSettings { Format = AudioFormat.Mp3, BitrateKbps = 192, Loudness = loudness };
        var plan = new AudioJobBuilder().BuildConversion(
            source,
            output,
            settings,
            analysis: analysis,
            sourceDuration: TimeSpan.FromSeconds(6));

        var arguments = plan.Arguments.ToList();
        var filterIndex = arguments.IndexOf("-af");
        Assert.True(filterIndex >= 0, "两遍响度必须通过 -af 传入测量值。");
        Assert.Contains($"measured_I={measurement.InputI}", arguments[filterIndex + 1], StringComparison.Ordinal);
        Assert.Contains("linear=true", arguments[filterIndex + 1], StringComparison.Ordinal);

        RunFfmpegOk("loudnorm-2pass", plan.Arguments);

        using var document = ProbeJson(
            "probe-loudnorm",
            output,
            "stream=codec_type,codec_name,sample_rate:format=duration");
        var audio = FfprobeJson.RequireStream(document, "audio");
        Assert.Equal("mp3", FfprobeJson.Text(audio, "codec_name"));
        Assert.Equal(48000, RequireNumber(audio, "sample_rate"));
        var duration = FfprobeJson.Number(FfprobeJson.RequireFormat(document), "duration");
        Assert.NotNull(duration);
        Assert.InRange(duration!.Value, 5.7, 6.3);

        var measured = await analyzer.AnalyzeAsync(
            output,
            new AudioLoudnessSettings { Mode = AudioLoudnessMode.EbuR128 });
        Assert.NotNull(measured.Loudnorm);
        var inputLufs = double.Parse(measured.Loudnorm!.InputI, CultureInfo.InvariantCulture);
        Assert.InRange(inputLufs, -18.5, -13.5);
    }

    [SmokeFact]
    public void ExtractAudio_FromVideoProducesPlayableTrack()
    {
        var source = Sources.Video();
        var output = WorkspacePath("extracted.mp3");
        var plan = new AudioJobBuilder().BuildExtractAudio(
            source,
            output,
            new AudioSettings { Format = AudioFormat.Mp3, BitrateKbps = 192 });

        RunFfmpegOk("extract-audio", plan.Arguments);

        using var document = ProbeJson(
            "probe-extracted",
            output,
            "stream=codec_type,codec_name,sample_rate,channels:format=duration");
        var audio = FfprobeJson.RequireStream(document, "audio");
        Assert.Equal("mp3", FfprobeJson.Text(audio, "codec_name"));
        Assert.Equal(48000, RequireNumber(audio, "sample_rate"));
        var duration = FfprobeJson.Number(FfprobeJson.RequireFormat(document), "duration");
        Assert.NotNull(duration);
        Assert.InRange(duration!.Value, 1.75, 2.25);
    }
}
