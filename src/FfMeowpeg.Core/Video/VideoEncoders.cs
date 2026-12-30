namespace FfMeowpeg.Core.Video;

public enum VideoCodecFamily
{
    H264,
    Hevc,
    Av1,
    Vp9,
    ProRes,
    DnxHr,
    Ffv1,
}

/// <summary>Static facts about one ffmpeg video encoder that drive the builder.</summary>
public sealed record VideoEncoderDefinition(
    VideoEncoder Encoder,
    string FfmpegName,
    VideoCodecFamily Family,
    bool IsHardware,
    bool SupportsTenBit,
    VideoQualityControl QualityControl,
    string DisplayName,
    int MaxQuality = 51);

public static class VideoEncoders
{
    public static IReadOnlyList<VideoEncoderDefinition> All { get; } =
    [
        new(VideoEncoder.LibX265, "libx265", VideoCodecFamily.Hevc, false, true, VideoQualityControl.Crf, "HEVC · libx265（CPU）"),
        new(VideoEncoder.LibX264, "libx264", VideoCodecFamily.H264, false, false, VideoQualityControl.Crf, "H.264 · libx264（CPU）"),
        new(VideoEncoder.NvencHevc, "hevc_nvenc", VideoCodecFamily.Hevc, true, true, VideoQualityControl.Cq, "HEVC · NVENC（硬件）"),
        new(VideoEncoder.NvencH264, "h264_nvenc", VideoCodecFamily.H264, true, false, VideoQualityControl.Cq, "H.264 · NVENC（硬件）"),
        new(VideoEncoder.NvencAv1, "av1_nvenc", VideoCodecFamily.Av1, true, true, VideoQualityControl.Cq, "AV1 · NVENC（硬件）", 63),
        new(VideoEncoder.AmfHevc, "hevc_amf", VideoCodecFamily.Hevc, true, true, VideoQualityControl.Cqp, "HEVC · AMF（AMD 硬件）"),
        new(VideoEncoder.AmfH264, "h264_amf", VideoCodecFamily.H264, true, false, VideoQualityControl.Cqp, "H.264 · AMF（AMD 硬件）"),
        new(VideoEncoder.AmfAv1, "av1_amf", VideoCodecFamily.Av1, true, true, VideoQualityControl.Cqp, "AV1 · AMF（AMD 硬件）", 63),
        new(VideoEncoder.QsvHevc, "hevc_qsv", VideoCodecFamily.Hevc, true, true, VideoQualityControl.GlobalQuality, "HEVC · QSV（Intel 硬件）"),
        new(VideoEncoder.QsvH264, "h264_qsv", VideoCodecFamily.H264, true, false, VideoQualityControl.GlobalQuality, "H.264 · QSV（Intel 硬件）"),
        new(VideoEncoder.QsvAv1, "av1_qsv", VideoCodecFamily.Av1, true, true, VideoQualityControl.GlobalQuality, "AV1 · QSV（Intel 硬件）", 63),
        new(VideoEncoder.SvtAv1, "libsvtav1", VideoCodecFamily.Av1, false, true, VideoQualityControl.Crf, "AV1 · SVT-AV1（CPU）", 63),
        new(VideoEncoder.Vp9, "libvpx-vp9", VideoCodecFamily.Vp9, false, true, VideoQualityControl.Crf, "VP9 · libvpx-vp9（CPU）", 63),
        new(VideoEncoder.ProRes, "prores_ks", VideoCodecFamily.ProRes, false, true, VideoQualityControl.None, "ProRes 422 HQ", 0),
        new(VideoEncoder.DnxHr, "dnxhd", VideoCodecFamily.DnxHr, false, true, VideoQualityControl.None, "DNxHR HQ/HQx", 0),
        new(VideoEncoder.Ffv1, "ffv1", VideoCodecFamily.Ffv1, false, true, VideoQualityControl.None, "FFV1 无损", 0),
    ];

    private static readonly Dictionary<VideoEncoder, VideoEncoderDefinition> ByEncoder =
        All.ToDictionary(definition => definition.Encoder);

    /// <summary>
    /// Looks up the static facts for a concrete encoder. <see cref="VideoEncoder.Auto"/> has no definition
    /// by design: it must be resolved by <see cref="AutoEncoderSelector"/> before a job is built.
    /// </summary>
    public static VideoEncoderDefinition Get(VideoEncoder encoder)
    {
        if (encoder == VideoEncoder.Auto)
        {
            throw new ArgumentException(
                "自动编码器必须先在页面解析为具体编码器，不能直接用于构建命令。",
                nameof(encoder));
        }

        return ByEncoder.TryGetValue(encoder, out var definition)
            ? definition
            : throw new ArgumentOutOfRangeException(nameof(encoder), encoder, "Unknown video encoder.");
    }

    /// <summary>
    /// Pixel format for the encoder and bit depth. Hardware encoders take <c>p010le</c> for 10-bit while
    /// CPU encoders take planar <c>yuv420p10le</c>; ProRes and DNxHR keep their 4:2:2 formats.
    /// </summary>
    /// <remarks>
    /// AMF and QSV take <c>nv12</c> for 8-bit: QSV does not list planar <c>yuv420p</c> at all, and AMF
    /// converts it internally, so the surface format is both native and always accepted.
    /// </remarks>
    public static string ResolvePixelFormat(VideoEncoderDefinition definition, bool tenBit)
    {
        if (definition.Encoder == VideoEncoder.ProRes)
        {
            return "yuv422p10le";
        }

        if (definition.Encoder == VideoEncoder.DnxHr)
        {
            return tenBit ? "yuv422p10le" : "yuv422p";
        }

        if (UsesNv12ForEightBit(definition.Encoder))
        {
            return tenBit ? "p010le" : "nv12";
        }

        return tenBit
            ? definition.IsHardware ? "p010le" : "yuv420p10le"
            : "yuv420p";
    }

    private static bool UsesNv12ForEightBit(VideoEncoder encoder) => encoder
        is VideoEncoder.AmfHevc
        or VideoEncoder.AmfH264
        or VideoEncoder.AmfAv1
        or VideoEncoder.QsvHevc
        or VideoEncoder.QsvH264
        or VideoEncoder.QsvAv1;
}
