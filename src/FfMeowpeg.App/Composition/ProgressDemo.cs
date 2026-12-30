using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Jobs;

namespace FfMeowpeg.App.Composition;

/// <summary>Debug-only hook used by the settings page to drive the global progress bar.</summary>
public interface IProgressDemo
{
    void Start(int concurrency);
}

#if DEBUG
/// <summary>
/// Debug-only progress source. It never replaces <see cref="IProgressAggregator"/>; it feeds the real
/// aggregator through <see cref="IProgressSink"/> exactly like <see cref="JobQueue"/> does, so the bottom
/// bar exercises the production aggregation path. One slot deliberately fails when concurrency allows it.
/// </summary>
public sealed class AggregatorProgressDemo : IProgressDemo, IDisposable
{
    private const int MaxConcurrency = 16;
    private static readonly string[] Extensions = ["mp4", "mov", "mkv", "m4a", "png", "webp"];
    private static readonly TimeSpan SimulatedDuration = TimeSpan.FromMinutes(2);

    private sealed class DemoJob
    {
        public DemoJob(Guid id, int slotIndex)
        {
            Id = id;
            SlotIndex = slotIndex;
        }

        public Guid Id { get; }

        public int SlotIndex { get; }

        public bool SimulateFailure => SlotIndex == 1;

        public JobState State { get; set; } = JobState.Running;

        public double Percent { get; set; }

        public double Speed { get; set; } = 1;
    }

    private readonly IProgressSink sink;
    private readonly object gate = new();
    private readonly Guid[] jobIds = new Guid[MaxConcurrency];
    private readonly bool[] usedIds = new bool[MaxConcurrency];
    private List<DemoJob> jobs = [];
    private Timer? timer;
    private int generation;
    private bool running;

    public AggregatorProgressDemo(IProgressSink sink)
    {
        this.sink = sink ?? throw new ArgumentNullException(nameof(sink));
        for (var index = 0; index < jobIds.Length; index++)
        {
            jobIds[index] = Guid.NewGuid();
        }
    }

    public void Start(int concurrency)
    {
        var count = Math.Clamp(concurrency, 1, MaxConcurrency);
        List<DemoJob> previous;
        List<DemoJob> created = [];
        int generationSnapshot;

        for (var index = 0; index < count; index++)
        {
            created.Add(new DemoJob(jobIds[index], index));
        }

        lock (gate)
        {
            generation++;
            generationSnapshot = generation;
            timer?.Dispose();
            timer = null;
            previous = jobs;
            jobs = created;
            running = true;
        }

        foreach (var job in previous)
        {
            if (IsTerminal(job.State))
            {
                continue;
            }

            sink.Report(new JobProgress(job.Id, JobState.Cancelled, Percent: job.Percent, Message: "演示已重新开始"));
            sink.ReleaseSlot(job.Id);
        }

        foreach (var job in created)
        {
            var fileName = $"示例任务_{job.SlotIndex + 1:00}.{Extensions[job.SlotIndex % Extensions.Length]}";
            if (usedIds[job.SlotIndex])
            {
                // Reusing the id resets the aggregator record instead of accumulating a new demo job.
                sink.Report(new JobProgress(job.Id, JobState.Pending, Message: "演示任务"));
            }
            else
            {
                sink.AddJob(job.Id, fileName);
                usedIds[job.SlotIndex] = true;
            }

            sink.AssignSlot(job.Id, job.SlotIndex);
            sink.Report(new JobProgress(
                job.Id,
                JobState.Running,
                Percent: 0,
                Duration: SimulatedDuration,
                Speed: job.Speed,
                Message: "演示任务"));
        }

        lock (gate)
        {
            timer = new Timer(_ => Tick(generationSnapshot), null, TimeSpan.Zero, TimeSpan.FromMilliseconds(400));
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            generation++;
            running = false;
            timer?.Dispose();
            timer = null;
        }
    }

    private void Tick(int tickGeneration)
    {
        List<JobProgress> reports = [];
        List<Guid> releases = [];

        lock (gate)
        {
            if (tickGeneration != generation || !running)
            {
                return;
            }

            foreach (var job in jobs)
            {
                if (job.State != JobState.Running)
                {
                    continue;
                }

                if (job.SimulateFailure && job.Percent >= 70)
                {
                    job.State = JobState.Failed;
                    reports.Add(new JobProgress(
                        job.Id,
                        JobState.Failed,
                        Percent: job.Percent,
                        Duration: SimulatedDuration,
                        Speed: job.Speed,
                        Message: "演示失败：模拟编码错误"));
                    releases.Add(job.Id);
                    continue;
                }

                job.Percent = Math.Min(100, job.Percent + Random.Shared.Next(2, 9));
                job.Speed = 0.7 + (Random.Shared.NextDouble() * 1.3);

                if (job.Percent >= 100)
                {
                    job.Percent = 100;
                    job.State = JobState.Completed;
                    reports.Add(new JobProgress(
                        job.Id,
                        JobState.Completed,
                        Percent: 100,
                        Duration: SimulatedDuration,
                        Speed: job.Speed));
                    releases.Add(job.Id);
                    continue;
                }

                reports.Add(new JobProgress(
                    job.Id,
                    JobState.Running,
                    Percent: job.Percent,
                    Duration: SimulatedDuration,
                    Speed: job.Speed,
                    Message: "演示任务"));
            }

            if (jobs.All(job => IsTerminal(job.State)))
            {
                running = false;
                timer?.Dispose();
                timer = null;
            }
        }

        foreach (var report in reports)
        {
            sink.Report(report);
        }

        foreach (var jobId in releases)
        {
            sink.ReleaseSlot(jobId);
        }
    }

    private static bool IsTerminal(JobState state) =>
        state is JobState.Completed or JobState.Failed or JobState.Cancelled or JobState.Skipped;
}
#endif
