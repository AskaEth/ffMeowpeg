using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Jobs;
using FfMeowpeg.Core.Media;
using FfMeowpeg.Core.Tests.Jobs;

namespace FfMeowpeg.Core.Tests.Media;

/// <summary>
/// Regression: the application-wide media probe is injected into the job queue, which probes every input
/// before running ffmpeg. Audio and subtitle jobs must not fail in that prepare step just because their
/// documents have no video stream.
/// </summary>
public sealed class MediaProbePrepareRegressionTests
{
    [Theory]
    [InlineData("song.mp3", "song.m4a", MediaKind.Audio)]
    [InlineData("subs.srt", "subs.srt", MediaKind.Subtitle)]
    public async Task Queue_CompletesAudioAndSubtitleJobsWithoutAVideoStream(
        string inputName,
        string outputName,
        MediaKind kind)
    {
        using var directory = new TempDirectory();
        var input = directory.Combine(inputName);
        await File.WriteAllTextAsync(input, "input");
        var output = directory.Combine(outputName);

        var runner = new FakeProcessRunner((request, _, _) =>
        {
            if (request.Arguments.Contains("-show_streams", StringComparer.Ordinal))
            {
                var json = inputName.EndsWith(".srt", StringComparison.OrdinalIgnoreCase)
                    ? MediaSamples.SubtitleSrt
                    : MediaSamples.AudioOnlyMp3;
                return Task.FromResult(new ProcessRunResult(0, json, string.Empty, TimeSpan.Zero));
            }

            FakeProcessRunner.WriteOutput(request);
            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        });

        var aggregator = new ProgressAggregator(slotCount: 1);
        var queue = new JobQueue(
            runner,
            new FakeOutputPlanner(),
            new FfprobeMediaProbe(runner),
            aggregator,
            new JobQueueOptions { Concurrency = 1 });

        var jobId = queue.Enqueue(new JobDefinition(
            kind,
            input,
            output,
            ["-i", input, "-c", "copy", output]));

        var summary = await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, summary.Completed);
        Assert.Equal(0, summary.Failed);
        Assert.Equal(JobState.Completed, aggregator.GetJobProgress(jobId)!.State);
    }
}
