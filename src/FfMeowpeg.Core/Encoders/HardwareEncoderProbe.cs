using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Video;

namespace FfMeowpeg.Core.Encoders;

/// <summary>Outcome of the one-frame trial encode for a single hardware encoder.</summary>
/// <param name="IsAvailable">Whether the 8-bit trial encode succeeded, i.e. the encoder can run here.</param>
/// <param name="TenBitAvailable">Whether the 10-bit variant ran as well; <c>false</c> when the encoder cannot carry 10-bit.</param>
/// <param name="Diagnostic">Why the encoder is unusable, or why the probe could not decide.</param>
public sealed record HardwareEncoderProbeResult(
    VideoEncoder Encoder,
    bool IsAvailable,
    bool TenBitAvailable,
    string? Diagnostic)
{
    /// <summary>
    /// The "cannot tell, assume it works" outcome: probing must never hide an encoder because the probe
    /// itself failed (missing ffmpeg, crashed process), only because the encoder rejected the encode.
    /// </summary>
    public static HardwareEncoderProbeResult AssumeAvailable(VideoEncoder encoder, string? diagnostic = null) =>
        new(encoder, true, VideoEncoders.Get(encoder).SupportsTenBit, diagnostic);
}

/// <summary>
/// Decides whether a hardware encoder actually works on this machine by encoding one frame to the null
/// muxer, and caches the verdict per encoder.
/// </summary>
/// <remarks>
/// <para>
/// <c>ffmpeg -encoders</c> only reports compile-time support: the shipped build lists hevc_amf, av1_amf
/// and all three QSV encoders on every machine. Whether they run depends on the GPU, the driver and even
/// the chip generation (RDNA2 cannot encode AV1; AMF 10-bit needs Adrenalin 23.30 or newer), so the only
/// trustworthy answer comes from a real encode.
/// </para>
/// <para>
/// Probes run one after another on purpose: each one opens a hardware session, and probing in parallel
/// can hit NVENC's concurrent-session limit or fight over the GPU, which would look like a failure.
/// Failures are cached too, so a machine without an Intel GPU pays for the QSV probes once.
/// </para>
/// <para>
/// The verdict is deliberately asymmetric, and both directions are intentional. A run that never
/// finishes — the timeout fires, or the process had to be killed — counts as <em>unavailable</em>:
/// an encoder that cannot deliver one frame in <see cref="DefaultTimeout"/> will not finish a real job,
/// and this is the only path that hides an encoder for a missing result rather than a rejection. Anything
/// that prevents the probe from running at all (missing ffmpeg, a crashed process, an unexpected
/// exception) fails open and keeps the encoder visible, because an infrastructure problem is not evidence
/// about the hardware.
/// </para>
/// </remarks>
public sealed class HardwareEncoderProbe
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private static readonly (string Marker, string Message)[] KnownFailures =
    [
        ("Cannot load nvcuda.dll", "未加载到 NVIDIA 驱动"),
        ("Driver does not support the required nvenc API version", "NVIDIA 驱动版本过旧，不支持所需的 NVENC API"),
        ("10-bit encoder is not supported by AMD GPU drivers versions lower than 23.30",
            "AMD 驱动低于 23.30，ffmpeg 拒绝 AMF 10bit 编码"),
        ("CreateComponent(AMFVideoEncoderHW_AV1)", "该 AMD 显卡没有 AV1 编码器（AV1 编码需要 RDNA3 及更新）"),
        ("CreateComponent(AMFVideoEncoderHW_HEVC)", "该 AMD 显卡没有 HEVC 编码器"),
        ("CreateComponent(AMFVideoEncoderHW_H264)", "该 AMD 显卡没有 H.264 编码器"),
        ("Error creating a MFX session", "未检测到可用的 Intel QSV 设备"),
        ("Unknown encoder", "当前 ffmpeg 未包含该编码器"),
    ];

    private readonly IProcessRunner _runner;
    private readonly string _ffmpegPath;
    private readonly TimeSpan _timeout;
    private readonly object _gate = new();
    private readonly Dictionary<VideoEncoder, Task<HardwareEncoderProbeResult>> _results = [];

    public HardwareEncoderProbe(IProcessRunner runner, string ffmpegPath = "ffmpeg", TimeSpan? timeout = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpegPath);
        _ffmpegPath = ffmpegPath;
        _timeout = timeout ?? DefaultTimeout;

        if (_timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "The probe timeout must be positive.");
        }
    }

    /// <summary>Probes one encoder, reusing a cached verdict (including a cached failure).</summary>
    public Task<HardwareEncoderProbeResult> ProbeAsync(
        VideoEncoder encoder,
        CancellationToken cancellationToken = default)
    {
        Task<HardwareEncoderProbeResult> probe;
        lock (_gate)
        {
            if (!_results.TryGetValue(encoder, out probe!))
            {
                probe = ProbeCoreAsync(encoder);
                _results[encoder] = probe;
            }
        }

        return cancellationToken.CanBeCanceled ? probe.WaitAsync(cancellationToken) : probe;
    }

    /// <summary>Probes every hardware encoder in table order and returns all verdicts.</summary>
    public async Task<IReadOnlyList<HardwareEncoderProbeResult>> ProbeHardwareAsync(
        CancellationToken cancellationToken = default)
    {
        var results = new List<HardwareEncoderProbeResult>();
        foreach (var definition in VideoEncoders.All)
        {
            if (!definition.IsHardware)
            {
                continue;
            }

            results.Add(await ProbeAsync(definition.Encoder, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    private async Task<HardwareEncoderProbeResult> ProbeCoreAsync(VideoEncoder encoder)
    {
        var definition = VideoEncoders.Get(encoder);
        if (!definition.IsHardware)
        {
            return HardwareEncoderProbeResult.AssumeAvailable(encoder);
        }

        var eightBit = await RunAsync(encoder, tenBit: false).ConfigureAwait(false);
        if (!eightBit.Available)
        {
            // The encoder cannot even run 8-bit, so the 10-bit variant has nothing to learn from it.
            return new HardwareEncoderProbeResult(encoder, false, false, eightBit.Diagnostic);
        }

        if (!definition.SupportsTenBit)
        {
            return new HardwareEncoderProbeResult(encoder, true, false, null);
        }

        var tenBit = await RunAsync(encoder, tenBit: true).ConfigureAwait(false);
        return new HardwareEncoderProbeResult(encoder, true, tenBit.Available, tenBit.Diagnostic);
    }

    private async Task<ProbeRun> RunAsync(VideoEncoder encoder, bool tenBit)
    {
        IReadOnlyList<string> arguments;
        try
        {
            arguments = VideoJobBuilder.BuildProbeArguments(encoder, tenBit);
        }
        catch (ArgumentException exception)
        {
            return new ProbeRun(false, exception.Message);
        }

        // The timeout owns its own token: the probe keeps running to completion even when the page that
        // asked for it goes away, so the cached verdict is not a cancellation artefact.
        using var timeout = new CancellationTokenSource(_timeout);
        ProcessRunResult result;
        try
        {
            result = await _runner
                .RunAsync(new ProcessRunRequest(_ffmpegPath, arguments), progress: null, timeout.Token)
                .ConfigureAwait(false);
        }
        // Timeout and kill count as unavailable (see the class remarks); only a probe that could not run
        // at all fails open, so a broken toolchain never hides a working encoder.
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return new ProbeRun(false, DescribeTimeout(encoder, tenBit));
        }
        catch (Exception exception)
        {
            return new ProbeRun(true, DescribeProbeFailure(exception));
        }

        if (result.WasCanceled)
        {
            return new ProbeRun(false, DescribeTimeout(encoder, tenBit));
        }

        return result.Succeeded
            ? new ProbeRun(true, null)
            : new ProbeRun(false, DescribeEncodeFailure(result));
    }

    private string DescribeTimeout(VideoEncoder encoder, bool tenBit) =>
        $"试编码超时：{VideoEncoders.Get(encoder).DisplayName} 的 {(tenBit ? "10bit" : "8bit")} 编码"
        + $"在 {_timeout.TotalSeconds:0.#} 秒内没有结果。";

    private static string DescribeProbeFailure(Exception exception) =>
        $"无法完成试编码探测（{exception.GetType().Name}：{exception.Message}），按可用处理。";

    private static string DescribeEncodeFailure(ProcessRunResult result)
    {
        var lines = result.StandardError
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(CleanLine)
            .Where(line => line.Length > 0)
            .ToArray();

        foreach (var (marker, message) in KnownFailures)
        {
            var line = lines.FirstOrDefault(candidate =>
                candidate.Contains(marker, StringComparison.OrdinalIgnoreCase));
            if (line is not null)
            {
                return $"{message}（{Truncate(line, 160)}）";
            }
        }

        return lines.Length > 0
            ? $"试编码失败：{Truncate(lines[^1], 200)}"
            : $"试编码失败，ffmpeg 退出码 {result.ExitCode}。";
    }

    /// <summary>Drops ffmpeg's <c>[hevc_amf @ 0x0000...]</c> prefix so the diagnostic reads as a sentence.</summary>
    private static string CleanLine(string line)
    {
        var trimmed = line.Trim();
        if (!trimmed.StartsWith('['))
        {
            return trimmed;
        }

        var closing = trimmed.IndexOf(']');
        return closing > 0 && trimmed[..closing].Contains('@')
            ? trimmed[(closing + 1)..].Trim()
            : trimmed;
    }

    private static string Truncate(string text, int limit) =>
        text.Length <= limit ? text : text[..limit] + "…";

    private readonly record struct ProbeRun(bool Available, string? Diagnostic);
}
