namespace FfMeowpeg.Core.Other;

public enum RepairMode
{
    /// <summary>Copy the streams and rebuild container timestamps; fastest and lossless.</summary>
    Remux,

    /// <summary>Decode and re-encode so damaged frames are dropped instead of copied.</summary>
    Reencode
}

/// <summary>
/// Tolerance settings for a damaged file. <c>-fflags +genpts+discardcorrupt</c> regenerates missing
/// presentation timestamps and drops corrupt packets; <c>-err_detect ignore_err</c> keeps the decoder
/// running past a broken frame. <see cref="RepairMode.Remux"/> copies the surviving streams,
/// <see cref="RepairMode.Reencode"/> re-encodes them.
/// </summary>
public sealed record RepairSettings
{
    public RepairMode Mode { get; init; } = RepairMode.Remux;

    public bool RebuildTimestamps { get; init; } = true;

    public bool DiscardCorrupt { get; init; } = true;

    public int Crf { get; init; } = 23;

    public string VideoCodec { get; init; } = "libx264";

    public string AudioCodec { get; init; } = "aac";

    public void Validate()
    {
        if (!Enum.IsDefined(Mode))
        {
            throw new ArgumentOutOfRangeException(nameof(Mode), Mode, "Unknown repair mode.");
        }

        if (Crf is < 0 or > 63)
        {
            throw new ArgumentOutOfRangeException(nameof(Crf), Crf, "CRF must be between 0 and 63.");
        }

        if (Mode == RepairMode.Reencode)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(VideoCodec);
            ArgumentException.ThrowIfNullOrWhiteSpace(AudioCodec);
        }
    }
}
