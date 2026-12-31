namespace FfMeowpeg.Core.Video;

public enum HevcCompressionLevel
{
    Quality,
    Balanced,
    SmallSize,
}

/// <summary>Starting points for the three compression levels, in each encoder's native units.</summary>
public static class HevcCompression
{
    public static int GetQuality(VideoEncoder encoder, HevcCompressionLevel level)
    {
        var balanced = encoder switch
        {
            VideoEncoder.LibX265 => 24,
            VideoEncoder.NvencHevc or VideoEncoder.QsvHevc => 23,
            VideoEncoder.AmfHevc => 22,
            _ => throw new ArgumentOutOfRangeException(nameof(encoder), encoder, "Expected a concrete HEVC encoder."),
        };

        return level switch
        {
            HevcCompressionLevel.Quality => balanced - 3,
            HevcCompressionLevel.Balanced => balanced,
            HevcCompressionLevel.SmallSize => balanced + 3,
            _ => throw new ArgumentOutOfRangeException(nameof(level), level, null),
        };
    }
}
