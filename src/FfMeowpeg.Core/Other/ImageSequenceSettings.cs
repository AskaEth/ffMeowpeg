namespace FfMeowpeg.Core.Other;

/// <summary>
/// The image2 demuxer settings used to turn a numbered still sequence into a video. The input is a
/// printf pattern such as <c>shot_%04d.png</c>; <see cref="ImageSequenceJobBuilder.TryCreatePattern"/>
/// derives it from a representative frame.
/// </summary>
public sealed record ImageSequenceSettings
{
    public double FrameRate { get; init; } = 25;

    /// <summary>
    /// First frame number of the sequence. image2 defaults to 0 with a search window of 0..4, so a
    /// sequence that starts at 42 needs this (the builder emits <c>-start_number</c>).
    /// </summary>
    public int StartNumber { get; init; }

    public string VideoCodec { get; init; } = "libx264";

    public int Crf { get; init; } = 20;

    public string PixelFormat { get; init; } = "yuv420p";

    public string? VideoFilter { get; init; }

    public void Validate()
    {
        if (!double.IsFinite(FrameRate) || FrameRate <= 0 || FrameRate > 240)
        {
            throw new ArgumentOutOfRangeException(
                nameof(FrameRate),
                FrameRate,
                "Sequence frame rate must be greater than 0 and at most 240.");
        }

        if (StartNumber < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(StartNumber),
                StartNumber,
                "Sequence start number must not be negative.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(VideoCodec);
        if (Crf is < 0 or > 63)
        {
            throw new ArgumentOutOfRangeException(nameof(Crf), Crf, "CRF must be between 0 and 63.");
        }

        if (string.IsNullOrWhiteSpace(PixelFormat))
        {
            throw new ArgumentException("A pixel format is required.", nameof(PixelFormat));
        }
    }
}
