namespace FfMeowpeg.Core.Other;

/// <summary>
/// User-facing timeline edit: <c>t -> Scale * t + Offset</c>. ffmpeg evaluates
/// <c>-itsoffset</c> <em>before</em> <c>-itsscale</c> (measured: <c>t -> scale * (t + offset)</c>),
/// so the builder passes <c>Offset / Scale</c> to get the documented semantics.
/// </summary>
/// <remarks>
/// Negative offsets are rejected. A text subtitle stream cannot express a cue before zero: the ASS
/// encoder writes illegal timestamps such as <c>0:00:00.-50</c> and the SRT muxer silently shifts the
/// whole axis instead of dropping the cue. Advance the timeline by trimming instead.
/// </remarks>
public sealed record SubtitleTiming
{
    public TimeSpan Offset { get; init; }

    public double Scale { get; init; } = 1;

    public void Validate()
    {
        if (!double.IsFinite(Scale) || Scale <= 0 || Scale > 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(Scale),
                Scale,
                "Subtitle timestamp scale must be greater than 0 and at most 100.");
        }

        if (Offset < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(Offset),
                Offset,
                "A negative subtitle offset produces invalid timestamps (ASS) or a silently shifted "
                + "axis (SRT); trim the range instead.");
        }
    }
}

/// <summary>
/// Keeps only the cues that overlap <see cref="Start"/>..<see cref="End"/> and rebases them to zero.
/// </summary>
/// <remarks>
/// The range is applied to the output, not to the input: an input-side <c>-ss</c>/<c>-t</c> only
/// shifts a text subtitle stream's timestamps and keeps every cue (and ASS output then contains
/// negative timestamps). The builder therefore emits output-side <c>-ss</c>/<c>-to</c> plus
/// <c>-output_ts_offset -start</c>. The window is interpreted on the timeline produced by
/// <see cref="SubtitleTiming"/> when both are set.
/// </remarks>
public sealed record SubtitleTrim(TimeSpan Start, TimeSpan? End = null)
{
    public void Validate()
    {
        if (Start < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(Start), Start, "Subtitle trim start must not be negative.");
        }

        if (End is { } end && end <= Start)
        {
            throw new ArgumentOutOfRangeException(nameof(End), end, "Subtitle trim end must be after the start.");
        }
    }
}

/// <summary>One input of a subtitle merge; <see cref="StreamIndex"/> selects its n-th subtitle stream.</summary>
public sealed record SubtitleMergeTrack(string Path, int StreamIndex = 0, string? Language = null, string? Title = null);
