using FfMeowpeg.Core.Audio;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Jobs;
using FfMeowpeg.Core.Tests.Execution;
using FfMeowpeg.Core.Tests.Jobs;

namespace FfMeowpeg.Core.Tests.Audio;

public sealed class AudioLoudnessAnalyzerTests
{
    private const string LoudnormJson = """
        [Parsed_loudnorm_0 @ 000001] 
        {
            "input_i" : "-20.1",
            "input_tp" : "-2.3",
            "input_lra" : "8.2",
            "input_thresh" : "-30.5",
            "output_i" : "-16.0",
            "output_tp" : "-1.5",
            "output_lra" : "8.2",
            "output_thresh" : "-26.3",
            "normalization_type" : "dynamic",
            "target_offset" : "0.3"
        }
        """;

    [Fact]
    public void BuildAnalysisArguments_Loudnorm_RequestsJson()
    {
        var analyzer = new AudioLoudnessAnalyzer(new StubProcessRunner((_, _) => StubProcessRunner.Success("")));

        var arguments = analyzer.BuildAnalysisArguments(
            "in.wav",
            new AudioLoudnessSettings { Mode = AudioLoudnessMode.EbuR128 },
            new AudioTrim(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)));

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin",
                "-ss", "5", "-t", "30", "-i", "in.wav",
                "-af", "loudnorm=I=-16:TP=-1.5:LRA=11:print_format=json",
                "-f", "null", "-",
            },
            arguments);
    }

    [Fact]
    public void BuildAnalysisArguments_Peak_UsesVolumedetect()
    {
        var analyzer = new AudioLoudnessAnalyzer(new StubProcessRunner((_, _) => StubProcessRunner.Success("")));

        var arguments = analyzer.BuildAnalysisArguments(
            "in.wav",
            new AudioLoudnessSettings { Mode = AudioLoudnessMode.Peak });

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-i", "in.wav",
                "-af", "volumedetect", "-f", "null", "-",
            },
            arguments);
    }

    [Fact]
    public async Task AnalyzeAsync_LoudnormParsesJsonFromFirstBrace()
    {
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(0, string.Empty, "noise before json\n" + LoudnormJson, TimeSpan.Zero));
        var analyzer = new AudioLoudnessAnalyzer(runner, "ffmpeg.exe");

        var analysis = await analyzer.AnalyzeAsync(
            "in.wav",
            new AudioLoudnessSettings { Mode = AudioLoudnessMode.EbuR128, Pass = AudioLoudnessPass.TwoPass });

        Assert.NotNull(analysis.Loudnorm);
        Assert.Equal("-20.1", analysis.Loudnorm!.InputI);
        Assert.Equal("-2.3", analysis.Loudnorm.InputTp);
        Assert.Equal("8.2", analysis.Loudnorm.InputLra);
        Assert.Equal("-30.5", analysis.Loudnorm.InputThresh);
        Assert.Equal("0.3", analysis.Loudnorm.TargetOffset);
        Assert.False(analysis.FellBackToSinglePass);
        Assert.Single(runner.Requests);
        Assert.Equal("ffmpeg.exe", runner.Requests[0].FileName);
    }

    [Fact]
    public async Task AnalyzeAsync_UnreadableJsonFallsBackToSinglePass()
    {
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(0, string.Empty, "no json here", TimeSpan.Zero));
        var analyzer = new AudioLoudnessAnalyzer(runner);

        var analysis = await analyzer.AnalyzeAsync(
            "in.wav",
            new AudioLoudnessSettings { Mode = AudioLoudnessMode.EbuR128, Pass = AudioLoudnessPass.TwoPass });

        Assert.Null(analysis.Loudnorm);
        Assert.True(analysis.FellBackToSinglePass);
        Assert.False(string.IsNullOrEmpty(analysis.Warning));
    }

    [Fact]
    public async Task AnalyzeAsync_NonZeroExitFallsBackToSinglePass()
    {
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(-22, string.Empty, "Invalid argument", TimeSpan.Zero));
        var analyzer = new AudioLoudnessAnalyzer(runner);

        var analysis = await analyzer.AnalyzeAsync(
            "in.wav",
            new AudioLoudnessSettings { Mode = AudioLoudnessMode.EbuR128, Pass = AudioLoudnessPass.TwoPass });

        Assert.True(analysis.FellBackToSinglePass);
        Assert.Contains("Invalid argument", analysis.Warning!);
    }

    [Fact]
    public async Task AnalyzeAsync_NonZeroExitWithLogSinkTranslatesAndWritesLog()
    {
        using var directory = new TempDirectory();
        const string stderr = "[h264_nvenc @ 0x1] Cannot load nvcuda.dll\nConversion failed!";
        var sink = new JobLogSink(new JobLogOptions { Directory = directory.Combine("logs") });
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(1, "analysis stdout", stderr, TimeSpan.Zero));
        var analyzer = new AudioLoudnessAnalyzer(runner, "ffmpeg.exe", sink);

        var analysis = await analyzer.AnalyzeAsync(
            "in.wav",
            new AudioLoudnessSettings { Mode = AudioLoudnessMode.EbuR128, Pass = AudioLoudnessPass.TwoPass });

        Assert.True(analysis.FellBackToSinglePass);
        Assert.Contains("NVIDIA 驱动库加载失败", analysis.Warning!);
        Assert.Contains("安装或更新 NVIDIA 驱动", analysis.Warning!);
        Assert.Contains("完整日志：", analysis.Warning!);
        Assert.DoesNotContain("Cannot load nvcuda.dll", analysis.Warning!);

        var logPath = Assert.Single(Directory.GetFiles(sink.Directory, "*.log"));
        var content = File.ReadAllText(logPath);
        Assert.Contains("Cannot load nvcuda.dll", content);
        Assert.Contains("analysis stdout", content);
        Assert.Contains("in.wav", content);
    }

    [Fact]
    public async Task AnalyzeAsync_Peak_ComputesGainToTarget()
    {
        var runner = new StubProcessRunner((_, _) =>
            new ProcessRunResult(0, string.Empty, "[Parsed_volumedetect_0] max_volume: -4.5 dB", TimeSpan.Zero));
        var analyzer = new AudioLoudnessAnalyzer(runner);

        var analysis = await analyzer.AnalyzeAsync(
            "in.wav",
            new AudioLoudnessSettings { Mode = AudioLoudnessMode.Peak, PeakTargetDb = -1 });

        Assert.Equal(3.5, analysis.PeakGainDb);
        Assert.Null(analysis.Warning);
    }

    [Fact]
    public void ParseLoudnormJson_RejectsNonFiniteValues()
    {
        const string json = """{"input_i":"-inf","input_tp":"-2.3","input_lra":"8.2","input_thresh":"-30.5","target_offset":"0.3"}""";

        Assert.Null(AudioLoudnessAnalyzer.ParseLoudnormJson(json));
    }

    [Fact]
    public void ParsePeakDb_IgnoresInfinitePeak()
    {
        Assert.Null(AudioLoudnessAnalyzer.ParsePeakDb("max_volume: -inf dB"));
        Assert.Equal(-2.5, AudioLoudnessAnalyzer.ParsePeakDb("max_volume: -2.5 dB"));
    }
}
