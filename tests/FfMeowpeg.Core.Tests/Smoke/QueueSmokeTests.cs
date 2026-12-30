using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Jobs;
using FfMeowpeg.Core.Media;
using FfMeowpeg.Core.Output;
using FfMeowpeg.Core.Tests.SmokeSupport;
using FfMeowpeg.Core.Video;
using Xunit.Abstractions;

namespace FfMeowpeg.Core.Tests.Smoke;

/// <summary>
/// Queue-level case: a real <see cref="JobQueue"/> with the real runner, planner and probe drives ffmpeg
/// through the planner's temporary name (<c>clip.part.mp4</c>, no <c>-f</c>) and commits the target.
/// </summary>
[Collection(SmokeCollection.Name)]
public sealed class QueueSmokeTests : SmokeTestBase
{
    public QueueSmokeTests(ITestOutputHelper output)
        : base(output)
    {
    }

    [SmokeFact]
    public async Task VideoJob_RunsThroughTheQueueWithPartTemporaryName()
    {
        var source = Sources.Video(2);
        var media = ProbeMedia(source);
        var output = WorkspacePath("clip.mp4");
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX264,
            Speed = VideoSpeed.Fast,
            Quality = 28,
            Container = VideoContainer.Mp4,
            BitDepth = VideoBitDepthMode.Eight,
            Audio = VideoAudioMode.Aac192,
        };
        var definition = VideoJobBuilder.BuildDefinition(source, output, settings, media);

        var runner = new RecordingProcessRunner(SmokeTools.Runner);
        var queue = new JobQueue(
            runner,
            new OutputPlanner(),
            new FfprobeMediaProbe(runner, Tools.FfprobePath),
            options: new JobQueueOptions
            {
                FfmpegExecutable = Tools.FfmpegPath,
                ConflictPolicy = OutputConflictPolicy.Rename,
            });

        queue.Enqueue(definition);
        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromMinutes(2));

        Assert.Equal(1, summary.Completed);
        Assert.Equal(0, summary.Failed);
        AssertFileNonEmpty("queue-output", output);

        var encode = runner.Requests.LastOrDefault(request =>
            string.Equals(request.FileName, Tools.FfmpegPath, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(encode);
        var temporary = OutputPlanner.GetTemporaryPath(output);
        Assert.Equal(temporary, encode!.Arguments[^1]);
        Assert.EndsWith(".part.mp4", encode.Arguments[^1], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-f", encode.Arguments);
        Assert.False(File.Exists(temporary), $"临时文件未清理：{temporary}");
        Assert.Empty(Directory.GetFiles(Workspace, "*.part.*"));

        AssertReadable("queue-probe", output);
        AssertDuration("queue-duration", output, 2);
    }
}
