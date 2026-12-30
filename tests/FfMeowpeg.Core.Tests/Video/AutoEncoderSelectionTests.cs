using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Video;

namespace FfMeowpeg.Core.Tests.Video;

public sealed class AutoEncoderSelectionTests
{
    public enum Verdict
    {
        Missing,
        Unavailable,
        EightBitOnly,
        TenBit,
    }

    [Theory]
    // No verdicts yet (probe running / probe layer failed): stay on the always-available CPU encoder.
    [InlineData(Verdict.Missing, Verdict.Missing, Verdict.Missing, false, VideoEncoder.LibX265)]
    [InlineData(Verdict.Missing, Verdict.Missing, Verdict.Missing, true, VideoEncoder.LibX265)]
    // A real verdict is enough to move past the encoders whose probing has not finished.
    [InlineData(Verdict.Missing, Verdict.TenBit, Verdict.Missing, false, VideoEncoder.QsvHevc)]
    // All hardware unusable: CPU fallback, both with and without a 10-bit requirement.
    [InlineData(Verdict.Unavailable, Verdict.Unavailable, Verdict.Unavailable, false, VideoEncoder.LibX265)]
    [InlineData(Verdict.Unavailable, Verdict.Unavailable, Verdict.Unavailable, true, VideoEncoder.LibX265)]
    // The first usable hardware candidate wins, in NVENC > QSV > AMF order.
    [InlineData(Verdict.TenBit, Verdict.TenBit, Verdict.TenBit, false, VideoEncoder.NvencHevc)]
    [InlineData(Verdict.Unavailable, Verdict.TenBit, Verdict.TenBit, false, VideoEncoder.QsvHevc)]
    [InlineData(Verdict.Unavailable, Verdict.Unavailable, Verdict.TenBit, false, VideoEncoder.AmfHevc)]
    // 8-bit hardware still encodes 8-bit jobs...
    [InlineData(Verdict.EightBitOnly, Verdict.TenBit, Verdict.TenBit, false, VideoEncoder.NvencHevc)]
    // ...but a 10-bit job skips it and continues down the list.
    [InlineData(Verdict.EightBitOnly, Verdict.TenBit, Verdict.Unavailable, true, VideoEncoder.QsvHevc)]
    [InlineData(Verdict.EightBitOnly, Verdict.EightBitOnly, Verdict.TenBit, true, VideoEncoder.AmfHevc)]
    [InlineData(Verdict.EightBitOnly, Verdict.Unavailable, Verdict.Unavailable, true, VideoEncoder.LibX265)]
    public void Policy_PicksExpectedHevcEncoder(
        Verdict nvenc,
        Verdict qsv,
        Verdict amf,
        bool requiresTenBit,
        VideoEncoder expected)
    {
        var capabilities = Capabilities(nvenc, qsv, amf);

        var selection = AutoEncoderSelector.Select(VideoEncoder.Auto, capabilities, requiresTenBit);

        Assert.Equal(expected, selection.Encoder);
        Assert.True(selection.IsAutomatic);
        Assert.NotEqual(VideoEncoder.Auto, selection.Encoder);
    }

    [Fact]
    public void Policy_WithoutAnyVerdicts_StaysOnLibX265UntilTheProbeFinishes()
    {
        // The probe runs from the constructor; before its verdicts arrive there is no evidence any hardware
        // encoder works, so Auto must not queue a job for one (the old libx265 default always worked).
        var selection = AutoEncoderSelector.Select(
            VideoEncoder.Auto,
            new Dictionary<VideoEncoder, EncoderCapability>(),
            requiresTenBit: false);

        Assert.Equal(VideoEncoder.LibX265, selection.Encoder);
        Assert.Contains("探测未完成", selection.Reason);
    }

    [Fact]
    public void Policy_ExplainsWhyNvencWasSkippedForTenBit()
    {
        var capabilities = Capabilities(Verdict.EightBitOnly, Verdict.TenBit, Verdict.Unavailable);

        var selection = AutoEncoderSelector.Select(VideoEncoder.Auto, capabilities, requiresTenBit: true);

        Assert.Equal(VideoEncoder.QsvHevc, selection.Encoder);
        Assert.Equal("NVENC 不支持 10bit；QSV 可用且支持 10bit", selection.Reason);
    }

    [Fact]
    public void Policy_FallbackReasonListsSkippedHardware()
    {
        var capabilities = Capabilities(Verdict.Unavailable, Verdict.EightBitOnly, Verdict.Unavailable);

        var selection = AutoEncoderSelector.Select(VideoEncoder.Auto, capabilities, requiresTenBit: true);

        Assert.Equal(VideoEncoder.LibX265, selection.Encoder);
        Assert.Equal("NVENC 不可用；QSV 不支持 10bit；AMF 不可用", selection.Reason);
    }

    [Fact]
    public void ManualChoice_AlwaysWinsOverProbeVerdicts()
    {
        var capabilities = Capabilities(Verdict.Unavailable, Verdict.Unavailable, Verdict.Unavailable);

        var selection = AutoEncoderSelector.Select(VideoEncoder.NvencHevc, capabilities, requiresTenBit: true);

        Assert.Equal(VideoEncoder.NvencHevc, selection.Encoder);
        Assert.False(selection.IsAutomatic);
        Assert.Contains("手动选择", selection.Reason);
    }

    [Fact]
    public void ResolveSettings_ReplacesAutoWithConcreteEncoder()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.Auto,
            BitDepth = VideoBitDepthMode.Ten,
            Container = VideoContainer.Mkv,
            Quality = 20,
        };
        var capabilities = Capabilities(Verdict.EightBitOnly, Verdict.TenBit, Verdict.Unavailable);

        var resolved = AutoEncoderSelector.ResolveSettings(settings, capabilities);

        Assert.NotEqual(VideoEncoder.Auto, resolved.Encoder);
        Assert.Equal(VideoEncoder.QsvHevc, resolved.Encoder);
        Assert.Equal(settings with { Encoder = VideoEncoder.QsvHevc }, resolved);
    }

    [Fact]
    public void ResolveSettings_LeavesExistingSettingsUntouched()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            BitDepth = VideoBitDepthMode.Ten,
        };
        var capabilities = Capabilities(Verdict.TenBit, Verdict.TenBit, Verdict.TenBit);

        var resolved = AutoEncoderSelector.ResolveSettings(settings, capabilities);

        Assert.Same(settings, resolved);
        Assert.Equal(VideoEncoder.LibX265, resolved.Encoder);
    }

    [Fact]
    public void ResolveSettings_UsesSourceTenBitFlagForAutoDepth()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.Auto,
            BitDepth = VideoBitDepthMode.Auto,
            Hdr = VideoHdrMode.Auto,
        };
        var capabilities = Capabilities(Verdict.EightBitOnly, Verdict.TenBit, Verdict.Unavailable);

        var eightBitBatch = AutoEncoderSelector.ResolveSettings(settings, capabilities, sourceNeedsTenBit: false);
        var tenBitBatch = AutoEncoderSelector.ResolveSettings(settings, capabilities, sourceNeedsTenBit: true);

        Assert.Equal(VideoEncoder.NvencHevc, eightBitBatch.Encoder);
        Assert.Equal(VideoEncoder.QsvHevc, tenBitBatch.Encoder);
    }

    [Theory]
    [InlineData(VideoBitDepthMode.Ten, VideoHdrMode.Auto, false, true)]
    [InlineData(VideoBitDepthMode.Ten, VideoHdrMode.Preserve, false, true)]
    [InlineData(VideoBitDepthMode.Ten, VideoHdrMode.TonemapToSdr, false, false)]
    // HDR on an 8-bit source still outputs 8 bits, matching VideoJobBuilder.ResolveTenBit.
    [InlineData(VideoBitDepthMode.Auto, VideoHdrMode.Preserve, false, false)]
    [InlineData(VideoBitDepthMode.Auto, VideoHdrMode.Preserve, true, true)]
    [InlineData(VideoBitDepthMode.Auto, VideoHdrMode.Auto, false, false)]
    [InlineData(VideoBitDepthMode.Auto, VideoHdrMode.Auto, true, true)]
    [InlineData(VideoBitDepthMode.Auto, VideoHdrMode.TonemapToSdr, true, false)]
    [InlineData(VideoBitDepthMode.Eight, VideoHdrMode.Preserve, true, false)]
    public void RequiresTenBit_MatchesTheBuilderBitDepthRules(
        VideoBitDepthMode bitDepth,
        VideoHdrMode hdr,
        bool sourceNeedsTenBit,
        bool expected)
    {
        Assert.Equal(expected, AutoEncoderSelector.RequiresTenBit(bitDepth, hdr, sourceNeedsTenBit));
    }

    [Theory]
    [InlineData(10, "yuv420p10le", true)]
    [InlineData(8, "p010le", true)]
    [InlineData(8, "yuv420p", false)]
    public void SourceIsTenBit_MatchesProbeDepthAndPixelFormat(int bitDepth, string pixelFormat, bool expected)
    {
        var source = new MediaInfo(
            "source.mp4",
            "mov,mp4,m4a,3gp,3g2,mj2",
            Streams:
            [
                new MediaStreamInfo(
                    0,
                    MediaStreamKind.Video,
                    "hevc",
                    BitDepth: bitDepth,
                    PixelFormat: pixelFormat),
            ]);

        Assert.Equal(expected, VideoJobBuilder.SourceIsTenBit(source));
    }

    [Fact]
    public void SourceIsTenBit_IsFalseWithoutVideoStream()
    {
        Assert.False(VideoJobBuilder.SourceIsTenBit(null));
        Assert.False(VideoJobBuilder.SourceIsTenBit(new MediaInfo("source.mp4", "mov,mp4,m4a,3gp,3g2,mj2")));
    }

    private static Dictionary<VideoEncoder, EncoderCapability> Capabilities(
        Verdict nvenc,
        Verdict qsv,
        Verdict amf)
    {
        var capabilities = new Dictionary<VideoEncoder, EncoderCapability>();
        AddIfProbed(capabilities, VideoEncoder.NvencHevc, nvenc);
        AddIfProbed(capabilities, VideoEncoder.QsvHevc, qsv);
        AddIfProbed(capabilities, VideoEncoder.AmfHevc, amf);
        return capabilities;
    }

    private static void AddIfProbed(
        Dictionary<VideoEncoder, EncoderCapability> capabilities,
        VideoEncoder encoder,
        Verdict verdict)
    {
        if (verdict != Verdict.Missing)
        {
            capabilities[encoder] = ToCapability(verdict);
        }
    }

    private static EncoderCapability ToCapability(Verdict verdict) => verdict switch
    {
        Verdict.Unavailable => new EncoderCapability(IsAvailable: false, TenBitAvailable: false),
        Verdict.EightBitOnly => new EncoderCapability(IsAvailable: true, TenBitAvailable: false),
        Verdict.TenBit => new EncoderCapability(IsAvailable: true, TenBitAvailable: true),
        _ => throw new ArgumentOutOfRangeException(nameof(verdict), verdict, null),
    };
}
