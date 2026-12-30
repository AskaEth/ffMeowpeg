using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Encoders;
using FfMeowpeg.Core.Tests.Jobs;
using FfMeowpeg.Core.Video;

namespace FfMeowpeg.Core.Tests.Encoders;

public sealed class HardwareEncoderProbeTests
{
    private static ProcessRunResult Success() => new(0, string.Empty, string.Empty, TimeSpan.FromMilliseconds(900));

    private static ProcessRunResult Failure(string standardError) =>
        new(-1313558101, string.Empty, standardError, TimeSpan.FromMilliseconds(900));

    private static FakeProcessRunner Runner(Func<ProcessRunRequest, ProcessRunResult> handler) =>
        new((request, _, _) => Task.FromResult(handler(request)));

    [Fact]
    public async Task AvailableEncoder_ProbesEightBitThenTenBit()
    {
        var runner = Runner(_ => Success());
        var probe = new HardwareEncoderProbe(runner, "ffmpeg.exe");

        var result = await probe.ProbeAsync(VideoEncoder.AmfHevc);

        Assert.True(result.IsAvailable);
        Assert.True(result.TenBitAvailable);
        Assert.Null(result.Diagnostic);
        Assert.Equal(2, runner.RequestCount);
        Assert.DoesNotContain("p010le", runner.Requests[0].Arguments);
        Assert.Contains("p010le", runner.Requests[1].Arguments);
        Assert.Contains("null", runner.Requests[1].Arguments);
    }

    [Fact]
    public async Task EightBitOnlyEncoder_IsProbedOnce()
    {
        var runner = Runner(_ => Success());
        var probe = new HardwareEncoderProbe(runner, "ffmpeg.exe");

        var result = await probe.ProbeAsync(VideoEncoder.AmfH264);

        Assert.True(result.IsAvailable);
        Assert.False(result.TenBitAvailable);
        Assert.Null(result.Diagnostic);
        Assert.Equal(1, runner.RequestCount);
    }

    [Fact]
    public async Task FailedEightBitProbe_SkipsTheTenBitProbeAndHidesTheEncoder()
    {
        var runner = Runner(_ => Failure(
            "[hevc_nvenc @ 00000289241c4840] Cannot load nvcuda.dll\n"
            + "[vost#0:0/hevc_nvenc @ 00000289241c45c0] Error while opening encoder"));

        var result = await new HardwareEncoderProbe(runner, "ffmpeg.exe")
            .ProbeAsync(VideoEncoder.NvencHevc);

        Assert.False(result.IsAvailable);
        Assert.False(result.TenBitAvailable);
        Assert.Contains("NVIDIA", result.Diagnostic);
        Assert.DoesNotContain("hevc_nvenc @", result.Diagnostic);
        Assert.Equal(1, runner.RequestCount);
    }

    [Fact]
    public async Task TenBitDriverGate_KeepsEncoderButReportsEightBitOnly()
    {
        var runner = new FakeProcessRunner((request, _, _) => Task.FromResult(
            request.Arguments.Contains("p010le")
                ? Failure(
                    "[hevc_amf @ 000001a916bfc5c0] 10-bit encoder is not supported by AMD GPU drivers "
                    + "versions lower than 23.30.\n"
                    + "[vost#0:0/hevc_amf @ 000001a916bf5740] Error while opening encoder")
                : Success()));

        var result = await new HardwareEncoderProbe(runner, "ffmpeg.exe").ProbeAsync(VideoEncoder.AmfHevc);

        Assert.True(result.IsAvailable);
        Assert.False(result.TenBitAvailable);
        Assert.Contains("23.30", result.Diagnostic);
        Assert.Equal(2, runner.RequestCount);
    }

    [Fact]
    public async Task AmfAv1ComponentFailure_ExplainsTheChipGeneration()
    {
        var runner = Runner(_ => Failure(
            "[av1_amf @ 0000025917dd4f40] CreateComponent(AMFVideoEncoderHW_AV1) failed with error 1"));

        var result = await new HardwareEncoderProbe(runner, "ffmpeg.exe").ProbeAsync(VideoEncoder.AmfAv1);

        Assert.False(result.IsAvailable);
        Assert.Contains("RDNA3", result.Diagnostic);
    }

    [Fact]
    public async Task QsvSessionFailure_ExplainsTheMissingDevice()
    {
        var runner = Runner(_ => Failure(
            "[hevc_qsv @ 000002577ed35040] Error creating a MFX session: -9.\n"
            + "[hevc_qsv @ 000002577ed35040] The current mfx implementation is not supported"));

        var result = await new HardwareEncoderProbe(runner, "ffmpeg.exe").ProbeAsync(VideoEncoder.QsvHevc);

        Assert.False(result.IsAvailable);
        Assert.Contains("QSV", result.Diagnostic);
    }

    [Fact]
    public async Task UnknownFailure_KeepsTheLastStderrLine()
    {
        var runner = Runner(_ => Failure("something the table does not know about"));

        var result = await new HardwareEncoderProbe(runner, "ffmpeg.exe").ProbeAsync(VideoEncoder.QsvH264);

        Assert.False(result.IsAvailable);
        Assert.Contains("something the table does not know about", result.Diagnostic);
        Assert.Contains("试编码失败", result.Diagnostic);
    }

    [Fact]
    public async Task Timeout_MarksTheEncoderUnavailable()
    {
        var runner = new FakeProcessRunner(async (_, _, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return Success();
        });

        var result = await new HardwareEncoderProbe(runner, "ffmpeg.exe", TimeSpan.FromMilliseconds(50))
            .ProbeAsync(VideoEncoder.QsvAv1);

        Assert.False(result.IsAvailable);
        Assert.Contains("超时", result.Diagnostic);
    }

    [Fact]
    public async Task ProbeThatCannotRun_LeavesTheEncoderVisible()
    {
        var runner = new FakeProcessRunner(
            (_, _, _) => throw new FileNotFoundException("ffmpeg.exe not found"));

        var result = await new HardwareEncoderProbe(runner, "missing.exe").ProbeAsync(VideoEncoder.AmfHevc);

        Assert.True(result.IsAvailable);
        Assert.True(result.TenBitAvailable);
        Assert.Contains("按可用处理", result.Diagnostic);
    }

    [Fact]
    public async Task CpuEncoder_IsNotProbed()
    {
        var runner = Runner(_ => Failure("should not run"));

        var result = await new HardwareEncoderProbe(runner, "ffmpeg.exe").ProbeAsync(VideoEncoder.LibX265);

        Assert.True(result.IsAvailable);
        Assert.True(result.TenBitAvailable);
        Assert.Null(result.Diagnostic);
        Assert.Equal(0, runner.RequestCount);
    }

    [Fact]
    public async Task VerdictsAreCachedIncludingFailures()
    {
        var runner = Runner(_ => Failure("[hevc_qsv] Error creating a MFX session: -9."));
        var probe = new HardwareEncoderProbe(runner, "ffmpeg.exe");

        var first = await probe.ProbeAsync(VideoEncoder.QsvHevc);
        var second = await probe.ProbeAsync(VideoEncoder.QsvHevc);

        Assert.Equal(first, second);
        Assert.Equal(1, runner.RequestCount);
    }

    [Fact]
    public async Task ConcurrentRequestsShareOneProbe()
    {
        var runner = new FakeProcessRunner(async (_, _, _) =>
        {
            await Task.Delay(20);
            return Success();
        });
        var probe = new HardwareEncoderProbe(runner, "ffmpeg.exe");

        var results = await Task.WhenAll(
            probe.ProbeAsync(VideoEncoder.QsvHevc),
            probe.ProbeAsync(VideoEncoder.QsvHevc));

        Assert.Equal(results[0], results[1]);
        Assert.Equal(2, runner.RequestCount);
    }

    [Fact]
    public async Task ProbeHardwareAsync_SkipsTenBitWhenEightBitFailsAndCoversEveryHardwareEncoder()
    {
        var runner = Runner(_ => Failure("Cannot load nvcuda.dll"));

        var results = await new HardwareEncoderProbe(runner, "ffmpeg.exe").ProbeHardwareAsync();

        Assert.Equal(9, results.Count);
        Assert.Equal(9, runner.RequestCount);
        Assert.All(results, result => Assert.False(result.IsAvailable));
        Assert.DoesNotContain(results, result => result.Encoder == VideoEncoder.LibX265);
        Assert.Equal(
            VideoEncoders.All.Where(definition => definition.IsHardware).Select(definition => definition.Encoder),
            results.Select(result => result.Encoder));
    }

    [Fact]
    public async Task ProbeHardwareAsync_OnAWorkingMachineProbesTenBitVariantsToo()
    {
        var runner = Runner(_ => Success());

        var results = await new HardwareEncoderProbe(runner, "ffmpeg.exe").ProbeHardwareAsync();

        Assert.All(results, result => Assert.True(result.IsAvailable));
        Assert.Equal(15, runner.RequestCount); // 9 encoders, 6 of them also probe 10-bit
    }
}
