using System.Globalization;
using FfMeowpeg.Core.Execution;

namespace FfMeowpeg.Core.Audio;

/// <summary>
/// The argv for one audio job and the output path it was built for. The path is included as the
/// last argument so <see cref="Jobs.JobQueue"/> can swap in its temporary file.
/// </summary>
public sealed record AudioJobPlan(IReadOnlyList<string> Arguments, string OutputPath);

/// <summary>
/// Builds ffmpeg argv lists for audio conversion, editing, loudness, extraction, concat, split and
/// muxing. Every command starts with the machine-readable progress protocol.
/// </summary>
public sealed class AudioJobBuilder
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public AudioJobPlan BuildConversion(
        string inputPath,
        string outputPath,
        AudioSettings settings,
        int audioStreamIndex = 0,
        AudioLoudnessAnalysis? analysis = null,
        TimeSpan? sourceDuration = null)
    {
        ValidatePaths(inputPath, outputPath, settings);
        ValidateStreamIndex(audioStreamIndex);

        var filter = BuildProcessingFilter(settings, analysis, ResolveEffectiveDuration(settings.Trim, sourceDuration));
        var builder = CreateBase();
        AddTrimmedInput(builder, inputPath, settings.Trim);
        builder.AddOutput(outputPath, output =>
        {
            output.Map($"0:a:{audioStreamIndex}");
            output.Flag("-vn");
            ApplyAudioCodec(output, settings);
            if (filter is not null)
            {
                output.AudioFilter(filter);
            }
        });

        return new AudioJobPlan(builder.Build(), outputPath);
    }

    /// <summary>Extracts one audio stream from a video or audio container and re-encodes it.</summary>
    public AudioJobPlan BuildExtractAudio(
        string inputPath,
        string outputPath,
        AudioSettings settings,
        int audioStreamIndex = 0,
        AudioLoudnessAnalysis? analysis = null,
        TimeSpan? sourceDuration = null) =>
        BuildConversion(inputPath, outputPath, settings, audioStreamIndex, analysis, sourceDuration);

    /// <summary>Muxes a replacement audio track into a video, copying the video stream untouched.</summary>
    public AudioJobPlan BuildMergeWithVideo(
        string videoPath,
        string audioPath,
        string outputPath,
        AudioSettings settings,
        AudioLoudnessAnalysis? analysis = null,
        TimeSpan? audioDuration = null)
    {
        ValidatePaths(audioPath, outputPath, settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(videoPath);

        var filter = BuildProcessingFilter(settings, analysis, ResolveEffectiveDuration(settings.Trim, audioDuration));
        var builder = CreateBase();
        builder.AddInput(videoPath);
        AddTrimmedInput(builder, audioPath, settings.Trim);
        builder.AddOutput(outputPath, output =>
        {
            output.Map("0:v:0");
            output.Map("1:a:0");
            output.VideoCodec("copy");
            ApplyAudioCodec(output, settings);
            if (filter is not null)
            {
                output.AudioFilter(filter);
            }

            output.Flag("-shortest");
        });

        return new AudioJobPlan(builder.Build(), outputPath);
    }

    /// <summary>Concatenates several inputs after normalising sample rate and channel layout.</summary>
    public AudioJobPlan BuildConcat(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        AudioSettings settings,
        AudioLoudnessAnalysis? analysis = null,
        TimeSpan? sourceDuration = null)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);
        if (inputPaths.Count < 2)
        {
            throw new ArgumentException("Concat needs at least two inputs.", nameof(inputPaths));
        }

        foreach (var path in inputPaths)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        settings.Validate();

        var (filter, label) = BuildConcatFilter(inputPaths.Count, settings, analysis, sourceDuration);
        var builder = CreateBase();
        foreach (var inputPath in inputPaths)
        {
            builder.AddInput(inputPath);
        }

        builder.AddOutput(outputPath, output =>
        {
            output.Option("-filter_complex", filter);
            output.Map(label);
            output.Flag("-vn");
            ApplyAudioCodec(output, settings);
        });

        return new AudioJobPlan(builder.Build(), outputPath);
    }

    /// <summary>
    /// Cuts a file into segments at the given points using the segment muxer. The output path is a
    /// pattern ending in <c>%03d</c>; multi-output jobs are not queued through the single-output queue.
    /// </summary>
    public AudioJobPlan BuildSplit(
        string inputPath,
        string outputDirectory,
        AudioSettings settings,
        IReadOnlyList<TimeSpan> splitPoints,
        AudioLoudnessAnalysis? analysis = null,
        TimeSpan? sourceDuration = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(splitPoints);
        settings.Validate();

        if (splitPoints.Count == 0)
        {
            throw new ArgumentException("At least one split point is required.", nameof(splitPoints));
        }

        var previous = TimeSpan.Zero;
        foreach (var point in splitPoints)
        {
            if (point <= previous)
            {
                throw new ArgumentException("Split points must be positive and strictly increasing.", nameof(splitPoints));
            }

            previous = point;
        }

        var extension = AudioFormatCatalog.GetExtension(settings.Format);
        var pattern = Path.Combine(
            outputDirectory,
            Path.GetFileNameWithoutExtension(inputPath) + "-%03d" + extension);
        var filter = BuildProcessingFilter(settings, analysis, ResolveEffectiveDuration(settings.Trim, sourceDuration));
        var segmentTimes = string.Join(",", splitPoints.Select(FormatSeconds));

        var builder = CreateBase();
        AddTrimmedInput(builder, inputPath, settings.Trim);
        builder.AddOutput(pattern, output =>
        {
            output.Map("0:a:0");
            output.Flag("-vn");
            ApplyAudioCodec(output, settings);
            if (filter is not null)
            {
                output.AudioFilter(filter);
            }

            output.Format("segment");
            output.Option("-segment_times", segmentTimes);
            // -reset_timestamps is an AVOption: the bare flag would swallow the output pattern.
            output.Option("-reset_timestamps", "1");
        });

        return new AudioJobPlan(builder.Build(), pattern);
    }

    /// <summary>
    /// Cuts a file into segments at the midpoints of detected silences. Combine with
    /// <see cref="AudioSilenceDetector"/> to split at natural pauses.
    /// </summary>
    public AudioJobPlan BuildSilenceSplit(
        string inputPath,
        string outputDirectory,
        AudioSettings settings,
        IReadOnlyList<AudioSilenceInterval> silenceIntervals,
        TimeSpan? totalDuration,
        TimeSpan minimumSilence,
        AudioLoudnessAnalysis? analysis = null,
        TimeSpan? sourceDuration = null)
    {
        ArgumentNullException.ThrowIfNull(silenceIntervals);

        var points = new AudioSilenceAnalysis(silenceIntervals).ComputeSplitPoints(totalDuration, minimumSilence);
        if (points.Count == 0)
        {
            throw new InvalidOperationException("No silence is long enough to split on.");
        }

        return BuildSplit(inputPath, outputDirectory, settings, points, analysis, sourceDuration);
    }

    private static FfmpegArgumentsBuilder CreateBase() =>
        FfmpegArgumentsBuilder.Create()
            .HideBanner()
            .NoStdin()
            .OverwriteOutput()
            .WithProgress();

    private static void AddTrimmedInput(FfmpegArgumentsBuilder builder, string path, AudioTrim? trim)
    {
        builder.AddInput(path, input =>
        {
            if (trim is null)
            {
                return;
            }

            if (trim.Start > TimeSpan.Zero)
            {
                input.Seek(trim.Start);
            }

            if (trim.Duration is { } duration)
            {
                input.Duration(duration);
            }
        });
    }

    private static void ApplyAudioCodec(FfmpegOutputOptions output, AudioSettings settings)
    {
        output.AudioCodec(GetCodec(settings));
        ApplyBitrateOptions(output, settings);

        if (settings.SampleRate is { } sampleRate)
        {
            output.Option("-ar", sampleRate.ToString(Invariant));
        }

        if (settings.Channels is { } channels)
        {
            output.Option("-ac", channels.ToString(Invariant));
        }

        ApplyBitDepthOptions(output, settings);
    }

    private static string GetCodec(AudioSettings settings) => settings.Format switch
    {
        AudioFormat.Mp3 => "libmp3lame",
        AudioFormat.Aac => "aac",
        AudioFormat.Opus => "libopus",
        AudioFormat.Flac => "flac",
        AudioFormat.Alac => "alac",
        AudioFormat.Wav => settings.BitDepth switch
        {
            24 => "pcm_s24le",
            32 => "pcm_s32le",
            _ => "pcm_s16le",
        },
        AudioFormat.Aiff => settings.BitDepth switch
        {
            24 => "pcm_s24be",
            32 => "pcm_s32be",
            _ => "pcm_s16be",
        },
        _ => throw new ArgumentOutOfRangeException(nameof(settings), settings.Format, "Unknown audio format."),
    };

    private static void ApplyBitrateOptions(FfmpegOutputOptions output, AudioSettings settings)
    {
        var bitrate = settings.BitrateKbps.ToString(Invariant) + "k";
        switch (settings.Format)
        {
            case AudioFormat.Mp3:
                if (settings.BitrateMode == AudioBitrateMode.Variable)
                {
                    output.Option("-q:a", settings.VbrQuality.ToString(Invariant));
                }
                else
                {
                    output.AudioBitrate(bitrate);
                }

                break;

            case AudioFormat.Aac:
                if (settings.BitrateMode == AudioBitrateMode.Variable)
                {
                    // Native AAC takes a 0.1-2.0 quality scale; 0 is the best point of VbrQuality.
                    var quality = 2 - settings.VbrQuality * (1.9 / 9);
                    output.Option("-q:a", quality.ToString("0.0", Invariant));
                }
                else
                {
                    output.AudioBitrate(bitrate);
                }

                break;

            case AudioFormat.Opus:
                output.AudioBitrate(bitrate);
                output.Option("-vbr", settings.BitrateMode == AudioBitrateMode.Variable ? "on" : "off");
                break;

            case AudioFormat.Flac:
                output.Option("-compression_level", "5");
                break;

            case AudioFormat.Alac:
            case AudioFormat.Wav:
            case AudioFormat.Aiff:
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(settings), settings.Format, "Unknown audio format.");
        }
    }

    private static void ApplyBitDepthOptions(FfmpegOutputOptions output, AudioSettings settings)
    {
        if (settings.BitDepth is not { } bitDepth)
        {
            return;
        }

        switch (settings.Format)
        {
            case AudioFormat.Flac:
                output.Option("-sample_fmt", bitDepth == 16 ? "s16" : "s32");
                if (bitDepth == 24)
                {
                    output.Option("-bits_per_raw_sample", "24");
                }

                break;

            case AudioFormat.Alac:
                output.Option("-sample_fmt", bitDepth == 16 ? "s16p" : "s32p");
                if (bitDepth == 24)
                {
                    output.Option("-bits_per_raw_sample", "24");
                }

                break;

            case AudioFormat.Wav:
            case AudioFormat.Aiff:
                // The PCM codec chosen by GetCodec already encodes the bit depth.
                break;

            default:
                // Lossy codecs do not take a bit depth.
                break;
        }
    }

    private static (string Filter, string Label) BuildConcatFilter(
        int inputCount,
        AudioSettings settings,
        AudioLoudnessAnalysis? analysis,
        TimeSpan? sourceDuration)
    {
        var sampleRate = settings.SampleRate ?? 48000;
        var layout = GetChannelLayout(settings.Channels);
        var parts = new List<string>();
        for (var index = 0; index < inputCount; index++)
        {
            parts.Add($"[{index}:a:0]aformat=sample_rates={sampleRate}:channel_layouts={layout}[s{index}]");
        }

        var labels = string.Concat(Enumerable.Range(0, inputCount).Select(index => $"[s{index}]"));
        parts.Add($"{labels}concat=n={inputCount}:v=0:a=1[cat]");

        var post = new List<string>();
        if (settings.Trim is { } trim)
        {
            post.Add(trim.Duration is { } duration
                ? $"atrim=start={FormatSeconds(trim.Start)}:duration={FormatSeconds(duration)}"
                : $"atrim=start={FormatSeconds(trim.Start)}");
        }

        var processing = BuildProcessingFilter(
            settings,
            analysis,
            ResolveEffectiveDuration(settings.Trim, sourceDuration));
        if (processing is not null)
        {
            post.Add(processing);
        }

        if (post.Count == 0)
        {
            return (string.Join(";", parts), "[cat]");
        }

        parts.Add($"[cat]{string.Join(",", post)}[aout]");
        return (string.Join(";", parts), "[aout]");
    }

    private static string? BuildProcessingFilter(
        AudioSettings settings,
        AudioLoudnessAnalysis? analysis,
        TimeSpan? effectiveDuration)
    {
        var processing = settings.Processing;
        var parts = new List<string>();

        if (processing.Denoise)
        {
            parts.Add($"afftdn=nr={FormatDouble(processing.DenoiseNoiseReductionDb)}:nf={FormatDouble(processing.DenoiseNoiseFloorDb)}");
        }

        if (processing.HighPassHz is { } highPass)
        {
            parts.Add($"highpass=f={highPass.ToString(Invariant)}");
        }

        if (processing.LowPassHz is { } lowPass)
        {
            parts.Add($"lowpass=f={lowPass.ToString(Invariant)}");
        }

        foreach (var band in processing.EqualizerBands)
        {
            parts.Add($"equalizer=f={band.FrequencyHz.ToString(Invariant)}:t=q:w={FormatDouble(band.Q)}:g={FormatDouble(band.GainDb)}");
        }

        if (processing.Compressor is { } compressor)
        {
            parts.Add(
                "acompressor="
                + $"threshold={FormatDouble(compressor.ThresholdDb)}dB"
                + $":ratio={FormatDouble(compressor.Ratio)}"
                + $":attack={FormatDouble(compressor.AttackMilliseconds)}"
                + $":release={FormatDouble(compressor.ReleaseMilliseconds)}");
        }

        var loudnessFilter = BuildLoudnessFilter(settings.Loudness, analysis);
        if (loudnessFilter is not null)
        {
            parts.Add(loudnessFilter);
        }

        if (processing.Limiter)
        {
            parts.Add($"alimiter=limit={FormatDouble(processing.LimiterLimit)}");
        }

        if (processing.Tempo is { } tempo)
        {
            parts.Add($"atempo={FormatDouble(tempo)}");
        }

        if (processing.FadeIn is { } fadeIn)
        {
            parts.Add($"afade=t=in:st=0:d={FormatSeconds(fadeIn)}");
        }

        if (processing.FadeOut is { } fadeOut)
        {
            if (effectiveDuration is not { } total)
            {
                throw new InvalidOperationException(
                    "A fade-out needs the output duration: set a trim duration or probe the source first.");
            }

            // The fade runs after atempo, so its timeline is the trimmed duration divided by the speed.
            var speed = processing.Tempo ?? 1;
            var outputSeconds = total.TotalSeconds / speed;
            var start = TimeSpan.FromSeconds(outputSeconds - fadeOut.TotalSeconds);
            if (start < TimeSpan.Zero)
            {
                throw new ArgumentException("Fade-out is longer than the output duration.", nameof(settings));
            }

            parts.Add($"afade=t=out:st={FormatSeconds(start)}:d={FormatSeconds(fadeOut)}");
        }

        return parts.Count == 0 ? null : string.Join(",", parts);
    }

    private static string? BuildLoudnessFilter(AudioLoudnessSettings loudness, AudioLoudnessAnalysis? analysis)
    {
        switch (loudness.Mode)
        {
            case AudioLoudnessMode.None:
                return null;

            case AudioLoudnessMode.EbuR128:
            {
                var filter =
                    "loudnorm="
                    + $"I={FormatDouble(loudness.TargetLoudnessLufs)}"
                    + $":TP={FormatDouble(loudness.TruePeakDb)}"
                    + $":LRA={FormatDouble(loudness.LoudnessRangeLu)}";

                if (loudness.Pass == AudioLoudnessPass.TwoPass && analysis?.Loudnorm is { } measurement)
                {
                    filter +=
                        $":measured_I={measurement.InputI}"
                        + $":measured_TP={measurement.InputTp}"
                        + $":measured_LRA={measurement.InputLra}"
                        + $":measured_thresh={measurement.InputThresh}"
                        + $":offset={measurement.TargetOffset}"
                        + ":linear=true";
                }

                return filter;
            }

            case AudioLoudnessMode.Peak:
                return analysis?.PeakGainDb is { } gain && double.IsFinite(gain)
                    ? $"volume={FormatDouble(gain)}dB"
                    : null;

            default:
                throw new ArgumentOutOfRangeException(nameof(loudness), loudness.Mode, "Unknown loudness mode.");
        }
    }

    private static TimeSpan? ResolveEffectiveDuration(AudioTrim? trim, TimeSpan? sourceDuration)
    {
        if (trim?.Duration is { } duration)
        {
            return duration;
        }

        if (sourceDuration is not { } total)
        {
            return null;
        }

        if (trim is { Start: var start })
        {
            var remaining = total - start;
            return remaining > TimeSpan.Zero ? remaining : null;
        }

        return total;
    }

    private static string GetChannelLayout(int? channels) => channels switch
    {
        1 => "mono",
        2 or null => "stereo",
        4 => "quad",
        6 => "5.1",
        8 => "7.1",
        _ => "stereo",
    };

    private static void ValidatePaths(string inputPath, string outputPath, AudioSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        settings.Validate();
    }

    private static void ValidateStreamIndex(int audioStreamIndex)
    {
        if (audioStreamIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(audioStreamIndex), audioStreamIndex, "Audio stream index must not be negative.");
        }
    }

    private static string FormatDouble(double value) => value.ToString("0.###", Invariant);

    private static string FormatSeconds(TimeSpan value) => FfmpegArgumentsBuilder.FormatSeconds(value);
}
