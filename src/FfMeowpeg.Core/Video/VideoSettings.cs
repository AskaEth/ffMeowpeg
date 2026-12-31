namespace FfMeowpeg.Core.Video;

/// <summary>
/// Output parameters for the video page. Everything the builder needs is a value here, so a job's
/// arguments can be reproduced from the settings that produced them.
/// </summary>
public sealed record VideoSettings
{
    /// <summary>
    /// Concrete encoder for the job. The default stays libx265 so settings written before automatic
    /// selection existed keep building the same command; <see cref="VideoEncoder.Auto"/> is only a panel
    /// value and is resolved by <see cref="AutoEncoderSelector.ResolveSettings"/> before a job is built.
    /// </summary>
    public VideoEncoder Encoder { get; init; } = VideoEncoder.LibX265;

    public VideoSpeed Speed { get; init; } = VideoSpeed.Balanced;

    /// <summary>CRF/CQ target in the 0-51 range (lower is better); ignored by intra-only codecs.</summary>
    public int Quality { get; init; } = 24;

    public VideoContainer Container { get; init; } = VideoContainer.Mp4;

    public VideoBitDepthMode BitDepth { get; init; } = VideoBitDepthMode.Auto;

    /// <summary>Target width; <c>null</c> keeps the source width.</summary>
    public int? Width { get; init; }

    /// <summary>Target height; <c>null</c> keeps the source height.</summary>
    public int? Height { get; init; }

    /// <summary>Fit landscape and portrait inputs in this square without upscaling.</summary>
    public int? MaxLongEdge { get; init; }

    /// <summary>Approximate size per file in decimal MB. Null uses the normal quality control.</summary>
    public double? TargetSizeMb { get; init; }

    public VideoCrop? Crop { get; init; }

    /// <summary>Target frame rate; <c>null</c> keeps the source frame rate.</summary>
    public double? FrameRate { get; init; }

    public VideoRotation Rotation { get; init; } = VideoRotation.None;

    public VideoDenoise Denoise { get; init; } = VideoDenoise.Off;

    public VideoSharpen Sharpen { get; init; } = VideoSharpen.Off;

    public bool Deinterlace { get; init; }

    public VideoHdrMode Hdr { get; init; } = VideoHdrMode.Auto;

    public VideoAudioMode Audio { get; init; } = VideoAudioMode.Aac192;

    public VideoBrand Brand { get; init; } = VideoBrand.Custom;

    /// <summary>Optional overrides applied after the generated encoder options; empty writes nothing.</summary>
    public VideoAdvancedSettings Advanced { get; init; } = new();
}

/// <summary>Source rectangle passed to the <c>crop</c> filter.</summary>
public sealed record VideoCrop(int Width, int Height, int X = 0, int Y = 0);
