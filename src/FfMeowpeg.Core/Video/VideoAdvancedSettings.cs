namespace FfMeowpeg.Core.Video;

/// <summary>
/// Optional overrides forwarded after the built-in encoder options. Every member is nullable: a null or
/// whitespace-only value writes nothing, so the default record keeps the generated command unchanged.
/// </summary>
public sealed record VideoAdvancedSettings
{
    /// <summary>GOP size in frames, not seconds (<c>-g</c>).</summary>
    public int? GopFrames { get; init; }

    /// <summary>Maximum B-frames between non-B frames (<c>-bf</c>).</summary>
    public int? BFrames { get; init; }

    /// <summary>Reference frames per P-frame (<c>-refs</c>).</summary>
    public int? ReferenceFrames { get; init; }

    /// <summary>Rate-control lookahead in frames; the option name depends on the encoder.</summary>
    public int? LookaheadFrames { get; init; }

    /// <summary>Maximum video bitrate in kbit/s (<c>-maxrate</c>).</summary>
    public int? MaxBitrateKbps { get; init; }

    /// <summary>Rate-control buffer size in kbit/s (<c>-bufsize</c>).</summary>
    public int? BufferSizeKbps { get; init; }

    /// <summary>Overrides the generated <c>-profile:v</c> value.</summary>
    public string? Profile { get; init; }

    /// <summary>Overrides the generated <c>-level</c> value.</summary>
    public string? Level { get; init; }

    /// <summary>Overrides the generated <c>-pix_fmt</c> value.</summary>
    public string? PixelFormat { get; init; }

    /// <summary>
    /// Encoder-private key=value pairs separated by <c>:</c>. CPU encoders merge them into their
    /// <c>-*params</c> option; NVENC/AMF/QSV receive each pair as an individual option.
    /// </summary>
    public string? EncoderPrivateParameters { get; init; }

    /// <summary>Extra video filters appended to the end of the generated filter chain.</summary>
    public string? ExtraVideoFilters { get; init; }

    /// <summary>Free-form extra output arguments, split quote-aware and never passed through a shell.</summary>
    public string? ExtraArguments { get; init; }
}
