namespace FfMeowpeg.Core.Image;

public enum ImageFitMode
{
    /// <summary>Fit inside the box, keeping the aspect ratio.</summary>
    Fit,

    /// <summary>Fill the box, keeping the aspect ratio, then crop the overflow.</summary>
    Fill,

    /// <summary>Use the exact box size, ignoring the aspect ratio.</summary>
    Stretch
}

/// <summary>
/// EXIF orientation handling. <see cref="Auto"/> keeps ffmpeg's autorotate (the default behaviour),
/// <see cref="Ignore"/> disables autorotate and leaves the pixels as stored, and the remaining values
/// force one EXIF orientation (1-8) on the decoded pixels.
/// </summary>
public enum ImageExifOrientation
{
    Auto,
    Ignore,
    Normal,
    FlipHorizontal,
    Rotate180,
    FlipVertical,
    Transpose,
    Rotate90Clockwise,
    Transverse,
    Rotate90CounterClockwise
}

public sealed record ImageResize(
    int? Width = null,
    int? Height = null,
    int? Percent = null,
    bool NoUpscale = false,
    ImageFitMode Fit = ImageFitMode.Fit);

public sealed record ImageCrop(int X, int Y, int Width, int Height);

/// <summary>Knobs for a still-image conversion.</summary>
public sealed record ImageSettings
{
    public ImageFormat Format { get; init; } = ImageFormat.Jpeg;

    /// <summary>Encoder quality from 1 (worst/smallest) to 100 (best/largest).</summary>
    public int Quality { get; init; } = 90;

    public bool Lossless { get; init; }

    public bool Progressive { get; init; }

    public ImageChromaSubsampling ChromaSubsampling { get; init; } = ImageChromaSubsampling.Auto;

    public ImageResize? Resize { get; init; }

    public ImageCrop? Crop { get; init; }

    /// <summary>Clockwise rotation in degrees: 0, 90, 180 or 270.</summary>
    public int RotationDegrees { get; init; }

    public ImageExifOrientation ExifOrientation { get; init; } = ImageExifOrientation.Auto;

    public int? Dpi { get; init; }

    public ImageMetadataPolicy Metadata { get; init; } = ImageMetadataPolicy.Preserve;
}

public enum ImageAnimatedFormat
{
    Gif,
    WebP,
    Apng
}

public enum ImagePaletteMode
{
    /// <summary>Build the palette inside the same ffmpeg run (split/palettegen/paletteuse).</summary>
    GeneratePerJob,

    /// <summary>Use a palette PNG produced by <c>BuildPalette</c>.</summary>
    Reuse
}

/// <summary>Knobs for turning a video (or a still image) into an animated GIF/WebP/APNG.</summary>
public sealed record AnimationSettings
{
    public ImageAnimatedFormat Format { get; init; } = ImageAnimatedFormat.Gif;

    public double FrameRate { get; init; } = 15;

    /// <summary>0 means loop forever; otherwise the number of repeats.</summary>
    public int LoopCount { get; init; }

    public int PaletteColors { get; init; } = 256;

    public ImagePaletteMode PaletteMode { get; init; } = ImagePaletteMode.GeneratePerJob;

    /// <summary>Palette PNG used when <see cref="PaletteMode"/> is <see cref="ImagePaletteMode.Reuse"/>.</summary>
    public string? PalettePath { get; init; }

    /// <summary>Target width in pixels; the height keeps the aspect ratio. Null keeps the source size.</summary>
    public int? Width { get; init; }

    public int Quality { get; init; } = 90;

    public bool Lossless { get; init; }

    /// <summary>
    /// Set for a still-image input: the input is looped (<c>-stream_loop -1</c>) for this many seconds so
    /// the <c>fps</c> filter can produce frames instead of an empty animation.
    /// </summary>
    public double? StillImageDurationSeconds { get; init; }

    public ImageMetadataPolicy Metadata { get; init; } = ImageMetadataPolicy.Preserve;
}

/// <summary>Knobs for splitting a video into a numbered frame sequence.</summary>
public sealed record FrameSequenceSettings
{
    /// <summary>Still-image codec used for each frame; GIF and animated formats are rejected.</summary>
    public ImageFormat FrameFormat { get; init; } = ImageFormat.Png;

    public double FrameRate { get; init; } = 15;

    public int StartNumber { get; init; } = 1;

    public int? Width { get; init; }

    public int Quality { get; init; } = 90;

    public ImageCrop? Crop { get; init; }

    public int RotationDegrees { get; init; }

    /// <summary>Set for a still-image input so the frame extraction has more than zero frames.</summary>
    public double? StillImageDurationSeconds { get; init; }

    public ImageMetadataPolicy Metadata { get; init; } = ImageMetadataPolicy.Preserve;
}

public enum ImageSequenceVideoFormat
{
    Mp4,
    Gif,
    WebP,
    Apng
}

/// <summary>Knobs for assembling a numbered frame sequence into a video or animation.</summary>
public sealed record SequenceVideoSettings
{
    public ImageSequenceVideoFormat Format { get; init; } = ImageSequenceVideoFormat.Mp4;

    public double FrameRate { get; init; } = 30;

    public int? Width { get; init; }

    /// <summary>CRF for the H.264 output.</summary>
    public int Crf { get; init; } = 20;

    public int Quality { get; init; } = 90;

    public int LoopCount { get; init; }

    public int PaletteColors { get; init; } = 256;

    public ImagePaletteMode PaletteMode { get; init; } = ImagePaletteMode.GeneratePerJob;

    public string? PalettePath { get; init; }

    public bool Lossless { get; init; }

    public ImageMetadataPolicy Metadata { get; init; } = ImageMetadataPolicy.Preserve;
}
