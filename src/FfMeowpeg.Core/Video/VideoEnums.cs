namespace FfMeowpeg.Core.Video;

/// <summary>Video encoders exposed by the video page, mapped to ffmpeg encoder names.</summary>
/// <remarks>
/// <see cref="Auto"/> is a page-level request, not an encoder: it stands for "pick the best HEVC encoder
/// on this machine" and is resolved into one of the concrete members before a <c>VideoSettings</c> value
/// leaves the page. It is deliberately last so the existing member values never shift.
/// </remarks>
public enum VideoEncoder
{
    LibX265,
    LibX264,
    NvencHevc,
    NvencH264,
    NvencAv1,
    AmfHevc,
    AmfH264,
    AmfAv1,
    QsvHevc,
    QsvH264,
    QsvAv1,
    SvtAv1,
    Vp9,
    ProRes,
    DnxHr,
    Ffv1,

    /// <summary>Let the page pick the best available HEVC encoder; resolved before a job is built.</summary>
    Auto,
}

/// <summary>How the encoder receives its quality target.</summary>
public enum VideoQualityControl
{
    /// <summary>Constant rate factor (<c>-crf</c>) for CPU encoders.</summary>
    Crf,

    /// <summary>Constant quality (<c>-cq</c> plus the NVENC VBR recipe) for hardware encoders.</summary>
    Cq,

    /// <summary>AMF constant quantizer (<c>-rc cqp -qp_i N -qp_p N</c>).</summary>
    Cqp,

    /// <summary>QSV intelligence constant quality (<c>-global_quality N</c>).</summary>
    GlobalQuality,

    /// <summary>Intra-only codecs (ProRes, DNxHR, FFV1) that take no quality value.</summary>
    None,
}

/// <summary>Encoder speed/quality trade-off, mapped to a per-encoder preset value.</summary>
public enum VideoSpeed
{
    Fast,
    Balanced,
    Quality,
}

public enum VideoContainer
{
    Mp4,
    Mkv,
    Mov,
    Webm,
    Ts,
}

public enum VideoBitDepthMode
{
    /// <summary>Use the source bit depth when the encoder supports 10-bit output.</summary>
    Auto,
    Eight,
    Ten,
}

public enum VideoAudioMode
{
    Copy,
    Aac192,
    Aac320,
    Opus192,
    Remove,
    Aac128,
}

public enum VideoDenoise
{
    Off,
    Light,
    Medium,
    Strong,
}

public enum VideoSharpen
{
    Off,
    Light,
    Medium,
    Strong,
}

public enum VideoRotation
{
    None,
    Clockwise90,
    CounterClockwise90,
    Rotate180,
    FlipHorizontal,
    FlipVertical,
}

public enum VideoHdrMode
{
    /// <summary>Keep HDR signalling only when the probe reports an HDR source colour description.</summary>
    Auto,

    /// <summary>Always write BT.2020/PQ signalling with encoder-private parameters.</summary>
    Preserve,

    /// <summary>Tone-map HDR to SDR BT.709, which always produces 8-bit output.</summary>
    TonemapToSdr,
}

public enum VideoBrand
{
    Custom,
    Sony,
    Dji,
    Canon,
    GoPro,
    IPhone,
}
