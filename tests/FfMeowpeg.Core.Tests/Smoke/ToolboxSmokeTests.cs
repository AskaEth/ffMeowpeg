using FfMeowpeg.Core.Audio;
using FfMeowpeg.Core.Other;
using FfMeowpeg.Core.Output;
using FfMeowpeg.Core.Tests.SmokeSupport;
using Xunit.Abstractions;

namespace FfMeowpeg.Core.Tests.Smoke;

[Collection(SmokeCollection.Name)]
public sealed class ToolboxSmokeTests(ITestOutputHelper output) : SmokeTestBase(output)
{
    [SmokeTheory]
    [InlineData(SnapshotFormat.Png, "png")]
    [InlineData(SnapshotFormat.Jpeg, "mjpeg")]
    public void Snapshot_SeeksAndWritesOneScaledFrame(SnapshotFormat format, string codec)
    {
        var settings = new SnapshotSettings(TimeSpan.FromMilliseconds(680), format, 160);
        var outputPath = WorkspacePath("截图 100%" + settings.FileSuffix + settings.Extension);
        var plan = new SnapshotJobBuilder().Build(Sources.Video(), outputPath, settings);
        var args = plan.Arguments.ToArray();
        args[^1] = OutputPlanner.GetTemporaryPath(plan.OutputPath);
        RunFfmpegOk("snapshot", args);
        File.Move(args[^1], plan.OutputPath);

        using var probe = ProbeJson(
            "probe-frame", outputPath, "stream=codec_name,width,height,nb_read_frames", countFrames: true);
        var stream = Assert.Single(FfprobeJson.Streams(probe));
        Assert.Equal(codec, FfprobeJson.Text(stream, "codec_name"));
        Assert.Equal(160, RequireNumber(stream, "width"));
        Assert.Equal(120, RequireNumber(stream, "height"));
        Assert.Equal(1, RequireNumber(stream, "nb_read_frames"));
    }

    [SmokeFact]
    public void Snapshot_SeekPastEndDoesNotReportSuccess()
    {
        var plan = new SnapshotJobBuilder().Build(
            Sources.Video(), WorkspacePath("late.png"), new SnapshotSettings(TimeSpan.FromSeconds(15)));
        var result = RunFfmpeg("seek-after-end", plan.Arguments);
        Assert.False(result.WasCanceled);
        Assert.False(result.Succeeded);
    }

    [SmokeTheory]
    [InlineData(AudioFormat.Mp3, "mp3")]
    [InlineData(AudioFormat.Aac, "aac")]
    [InlineData(AudioFormat.Flac, "flac")]
    [InlineData(AudioFormat.Wav, "pcm_s16le")]
    public void AudioConcat_JoinsMonoVideoSoundtrackAndStereoWave(AudioFormat format, string codec)
    {
        var path = WorkspacePath("首段_joined" + AudioFormatCatalog.GetExtension(format));
        var settings = new AudioSettings { Format = format, SampleRate = 48000, Channels = 2 };
        var plan = new AudioJobBuilder().BuildConcat([Sources.Video(1), Sources.Wave(2)], path, settings);
        RunFfmpegOk("join", plan.Arguments);
        using var probe = ProbeJson("probe-joined", path, "stream=codec_name,channels,sample_rate:format=duration");
        var stream = Assert.Single(FfprobeJson.Streams(probe));
        Assert.Equal(codec, FfprobeJson.Text(stream, "codec_name"));
        Assert.Equal(2, RequireNumber(stream, "channels"));
        Assert.Equal(48000, RequireNumber(stream, "sample_rate"));
        Assert.InRange(RequireNumber(FfprobeJson.RequireFormat(probe), "duration"), 2.95, 3.15);
    }
}
