using FfMeowpeg.Core.Execution;

namespace FfMeowpeg.Core.Tests.Execution;

public sealed class FfmpegProgressParserTests
{
    // Captured from ffmpeg 8.1.1 with: -progress pipe:1 -nostats -stats_period 0.5
    private const string CapturedBlocks = """
        frame=7
        fps=0.00
        stream_0_0_q=21.0
        bitrate=   1.4kbits/s
        total_size=48
        out_time_us=280000
        out_time_ms=280000
        out_time=00:00:00.280000
        dup_frames=0
        drop_frames=0
        speed=0.546x
        progress=continue
        frame=20
        fps=19.35
        stream_0_0_q=20.0
        bitrate=   0.5kbits/s
        total_size=48
        out_time_us=800000
        out_time_ms=800000
        out_time=00:00:00.800000
        dup_frames=0
        drop_frames=0
        speed=0.774x
        progress=continue
        frame=33
        fps=21.21
        stream_0_0_q=21.0
        bitrate=   0.3kbits/s
        total_size=48
        out_time_us=1320000
        out_time_ms=1320000
        out_time=00:00:01.320000
        dup_frames=0
        drop_frames=0
        speed=0.848x
        progress=continue
        frame=45
        fps=21.83
        stream_0_0_q=21.0
        bitrate=   0.2kbits/s
        total_size=48
        out_time_us=1800000
        out_time_ms=1800000
        out_time=00:00:01.800000
        dup_frames=0
        drop_frames=0
        speed=0.873x
        progress=continue
        frame=58
        fps=22.47
        stream_0_0_q=21.0
        bitrate=   0.2kbits/s
        total_size=48
        out_time_us=2320000
        out_time_ms=2320000
        out_time=00:00:02.320000
        dup_frames=0
        drop_frames=0
        speed=0.899x
        progress=continue
        frame=71
        fps=22.89
        stream_0_0_q=21.0
        bitrate=   0.1kbits/s
        total_size=48
        out_time_us=2840000
        out_time_ms=2840000
        out_time=00:00:02.840000
        dup_frames=0
        drop_frames=0
        speed=0.916x
        progress=continue
        frame=100
        fps=28.52
        stream_0_0_q=-1.0
        bitrate= 687.6kbits/s
        total_size=343790
        out_time_us=4000000
        out_time_ms=4000000
        out_time=00:00:04.000000
        dup_frames=0
        drop_frames=0
        speed=1.14x
        progress=end
        """;

    [Fact]
    public void Feed_EmitsOneSnapshotPerBlock()
    {
        var parser = new FfmpegProgressParser();
        var snapshots = new List<FfmpegProgressSnapshot>();

        foreach (var line in CapturedBlocks.Split('\n'))
        {
            if (parser.Feed(line) is { } snapshot)
            {
                snapshots.Add(snapshot);
            }
        }

        Assert.Equal(
            new[] { false, false, false, false, false, false, true },
            snapshots.Select(snapshot => snapshot.IsFinal));
        Assert.False(snapshots[0].IsFinal);
        Assert.Equal(TimeSpan.FromSeconds(0.28), snapshots[0].OutTime);
        Assert.Equal(0.546, snapshots[0].Speed, 3);
        Assert.Equal(7, snapshots[0].Frame);
        Assert.Equal(48, snapshots[0].TotalSize);

        var last = snapshots[^1];
        Assert.True(last.IsFinal);
        Assert.Equal(TimeSpan.FromSeconds(4), last.OutTime);
        Assert.Equal(1.14, last.Speed, 3);
        Assert.Equal(28.52, last.FramesPerSecond, 3);
        Assert.Equal(100, last.Frame);
        Assert.Equal(343790, last.TotalSize);
    }

    [Fact]
    public void Feed_UsesOutTimeUsAndIgnoresOutTimeMs()
    {
        var parser = new FfmpegProgressParser();
        FfmpegProgressSnapshot? snapshot = null;

        foreach (var line in new[]
                 {
                     "bitrate= 175.3kbits/s",
                     "total_size=85883",
                     "out_time_us=3920000",
                     "out_time_ms=3920000",
                     "out_time=00:00:03.920000",
                     "speed=11.2x",
                     "progress=end",
                 })
        {
            snapshot = parser.Feed(line) ?? snapshot;
        }

        Assert.NotNull(snapshot);
        Assert.Equal(TimeSpan.FromSeconds(3.92), snapshot.OutTime);
    }

    [Fact]
    public void Feed_ToleratesUnavailableFirstBlock()
    {
        var parser = new FfmpegProgressParser();
        FfmpegProgressSnapshot? snapshot = null;

        foreach (var line in new[]
                 {
                     "frame=N/A",
                     "fps=N/A",
                     "bitrate=N/A",
                     "total_size=N/A",
                     "out_time_us=N/A",
                     "out_time_ms=N/A",
                     "out_time=N/A",
                     "dup_frames=0",
                     "drop_frames=0",
                     "speed=N/A",
                     "progress=continue",
                 })
        {
            snapshot = parser.Feed(line) ?? snapshot;
        }

        Assert.NotNull(snapshot);
        Assert.False(snapshot.IsFinal);
        Assert.Null(snapshot.OutTime);
        Assert.Null(snapshot.Frame);
        Assert.Null(snapshot.TotalSize);
        Assert.Equal(0, snapshot.Speed);
        Assert.Equal(0, snapshot.FramesPerSecond);
    }

    [Fact]
    public void Feed_IgnoresStatsSummaryAndUnknownKeys()
    {
        var parser = new FfmpegProgressParser();

        Assert.Null(parser.Feed("frame=   59 fps=0.0 q=-1.0 Lsize=     483KiB time=00:00:01.96 bitrate=2008.0kbits/s speed= 566x elapsed=0:00:00.00"));
        Assert.Null(parser.Feed("stream_0_0_q=21.0"));
        Assert.Null(parser.Feed("some_unknown_key=value"));
        Assert.Null(parser.Feed("Input #0, mov,mp4,m4a,3gp,3g2,mj2, from 'clip.mp4':"));
        Assert.Null(parser.Complete());

        Assert.NotNull(parser.Feed("progress=continue"));
        Assert.True(parser.Complete() is null);
    }

    [Fact]
    public void Complete_EmitsBlockWithoutTrailingProgressLine()
    {
        var parser = new FfmpegProgressParser();
        parser.Feed("frame=10");
        parser.Feed("out_time_us=0");
        parser.Feed("speed=N/A");

        var snapshot = parser.Complete();

        Assert.NotNull(snapshot);
        Assert.False(snapshot.IsFinal);
        Assert.Equal(TimeSpan.Zero, snapshot.OutTime);
        Assert.Equal(10, snapshot.Frame);
        Assert.Null(parser.Complete());
    }
}
