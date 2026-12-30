using FfMeowpeg.Core.Execution;

namespace FfMeowpeg.Core.Other;

/// <summary>
/// Builds ffmpeg argv lists for subtitle conversion, time-shifting/scaling, time-range extraction
/// (split) and multi-track merging. Every command starts with the machine-readable progress protocol.
/// </summary>
/// <remarks>
/// <para>
/// Shift and scale rely on the input options <c>-itsscale</c> and <c>-itsoffset</c>. ffmpeg applies
/// the offset before the scale (measured: <c>t -> scale * (t + itsoffset)</c>), so the builder emits
/// <c>offset / scale</c> and the documented semantics become <c>t -> scale * t + offset</c>.
/// </para>
/// <para>
/// Extraction must be done on the output side. An input-side <c>-ss</c>/<c>-t</c> only shifts a text
/// subtitle stream: every cue survives, and ASS output then contains illegal negative timestamps.
/// The builder emits <c>-ss</c>/<c>-to</c> as output options, which drops the cues outside the window
/// and rebases the rest so the first kept cue starts at zero. ffmpeg 9.1 does that rebasing itself
/// (8.1.1 needed an explicit <c>-output_ts_offset -start</c>, which 9.1 now absorbs), so adding the
/// offset again would shift the stream earlier by the gap between the window start and the first
/// cue. <c>-to</c> is an absolute position on the input timeline (verified with ffmpeg 9.1: a
/// 5.5..15.5 window keeps only the 10s cue, at 4.5s; the 18s cue is dropped).
/// </para>
/// </remarks>
public sealed class SubtitleJobBuilder
{
    /// <summary>Converts one subtitle file, optionally shifting and scaling its timeline.</summary>
    public OtherJobPlan BuildConvert(
        string inputPath,
        string outputPath,
        SubtitleFormat outputFormat,
        SubtitleTiming? timing = null)
    {
        ValidateOutput(inputPath, outputPath, outputFormat);
        var builder = OtherArguments.CreateBase();
        AddInput(builder, inputPath, timing);
        AddSubtitleOutput(builder, outputPath, outputFormat);
        return new OtherJobPlan(builder.Build(), outputPath);
    }

    /// <summary>Extracts the cues that overlap the range, rebased so the range starts at zero.</summary>
    public OtherJobPlan BuildTrim(
        string inputPath,
        string outputPath,
        SubtitleFormat outputFormat,
        SubtitleTrim trim,
        SubtitleTiming? timing = null)
    {
        ArgumentNullException.ThrowIfNull(trim);
        trim.Validate();
        ValidateOutput(inputPath, outputPath, outputFormat);

        var builder = OtherArguments.CreateBase();
        AddInput(builder, inputPath, timing);
        builder.AddOutput(outputPath, output =>
        {
            if (trim.Start > TimeSpan.Zero)
            {
                // Output-side seek: cues before the window are dropped and the first kept cue is rebased to zero.
                output.Option("-ss", OtherArguments.Seconds(trim.Start));
            }

            if (trim.End is { } end)
            {
                output.Option("-to", OtherArguments.Seconds(end));
            }

            output.Map("0:s:0");
            output.SubtitleCodec(SubtitleFormatCatalog.GetCodec(outputFormat));
        });

        return new OtherJobPlan(builder.Build(), outputPath);
    }

    /// <summary>
    /// Merges several subtitle files into one Matroska file with one subtitle track per input.
    /// Each input is mapped explicitly; WebVTT is rejected because Matroska cannot carry it.
    /// </summary>
    public OtherJobPlan BuildMerge(
        IReadOnlyList<SubtitleMergeTrack> tracks,
        string outputPath,
        SubtitleFormat outputFormat = SubtitleFormat.SubRip)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        if (tracks.Count < 2)
        {
            throw new ArgumentException("A subtitle merge needs at least two inputs.", nameof(tracks));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (!SubtitleFormatCatalog.CanMergeIntoContainer(outputFormat))
        {
            throw new ArgumentException(
                $"{SubtitleFormatCatalog.GetDisplayName(outputFormat)} cannot be muxed into one container; use SRT or ASS.",
                nameof(outputFormat));
        }

        OtherArguments.EnsureExtension(outputPath, ".mkv", nameof(outputPath));

        foreach (var track in tracks)
        {
            ValidateMergeTrack(track);
        }

        var builder = OtherArguments.CreateBase();
        foreach (var track in tracks)
        {
            builder.AddInput(track.Path);
        }

        builder.AddOutput(outputPath, output =>
        {
            for (var index = 0; index < tracks.Count; index++)
            {
                output.Map($"{index}:s:{tracks[index].StreamIndex}");
            }

            for (var index = 0; index < tracks.Count; index++)
            {
                var track = tracks[index];
                if (!string.IsNullOrWhiteSpace(track.Language))
                {
                    output.Option(
                        $"-metadata:s:s:{index}",
                        $"language={track.Language.Trim()}");
                }

                if (!string.IsNullOrWhiteSpace(track.Title))
                {
                    output.Option($"-metadata:s:s:{index}", $"title={track.Title.Trim()}");
                }
            }

            output.SubtitleCodec(SubtitleFormatCatalog.GetCodec(outputFormat));
        });

        return new OtherJobPlan(builder.Build(), outputPath);
    }

    private static void ValidateOutput(string inputPath, string outputPath, SubtitleFormat outputFormat)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (!Enum.IsDefined(outputFormat))
        {
            throw new ArgumentOutOfRangeException(nameof(outputFormat), outputFormat, "Unknown subtitle format.");
        }

        OtherArguments.EnsureExtension(
            outputPath,
            SubtitleFormatCatalog.GetExtension(outputFormat),
            nameof(outputPath));
    }

    private static void ValidateMergeTrack(SubtitleMergeTrack track)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(track.Path);
        if (track.StreamIndex < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(track),
                track.StreamIndex,
                "Subtitle stream index must not be negative.");
        }

        ValidateMetadataValue(track.Language, "language");
        ValidateMetadataValue(track.Title, "title");
    }

    private static void ValidateMetadataValue(string? value, string name)
    {
        if (value is not null && value.IndexOf('=') >= 0)
        {
            throw new ArgumentException($"A subtitle track {name} must not contain '='.", name);
        }
    }

    private static void AddInput(FfmpegArgumentsBuilder builder, string inputPath, SubtitleTiming? timing)
    {
        builder.AddInput(inputPath, input => ApplyTiming(input, timing));
    }

    private static void ApplyTiming(FfmpegInputOptions input, SubtitleTiming? timing)
    {
        if (timing is null)
        {
            return;
        }

        timing.Validate();
        if (timing.Scale != 1)
        {
            input.Option("-itsscale", OtherArguments.Number(timing.Scale));
        }

        if (timing.Offset != TimeSpan.Zero)
        {
            // ffmpeg computes scale * (t + itsoffset); divide so the user-facing math is scale*t + offset.
            var ffmpegOffset = TimeSpan.FromTicks((long)Math.Round(timing.Offset.Ticks / timing.Scale));
            input.Option("-itsoffset", OtherArguments.Seconds(ffmpegOffset));
        }
    }

    private static void AddSubtitleOutput(
        FfmpegArgumentsBuilder builder,
        string outputPath,
        SubtitleFormat outputFormat)
    {
        builder.AddOutput(outputPath, output =>
        {
            output.Map("0:s:0");
            output.SubtitleCodec(SubtitleFormatCatalog.GetCodec(outputFormat));
        });
    }
}
