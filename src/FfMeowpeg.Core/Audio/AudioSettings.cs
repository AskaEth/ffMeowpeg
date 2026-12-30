namespace FfMeowpeg.Core.Audio;

public enum AudioFormat
{
    Mp3,
    Aac,
    Opus,
    Flac,
    Alac,
    Wav,
    Aiff
}

public enum AudioBitrateMode
{
    Constant,
    Variable
}

public enum AudioLoudnessMode
{
    None,
    EbuR128,
    Peak
}

public enum AudioLoudnessPass
{
    Single,
    TwoPass
}

public static class AudioFormatCatalog
{
    public static string GetExtension(AudioFormat format) => format switch
    {
        AudioFormat.Mp3 => ".mp3",
        AudioFormat.Aac => ".m4a",
        AudioFormat.Opus => ".opus",
        AudioFormat.Flac => ".flac",
        AudioFormat.Alac => ".m4a",
        AudioFormat.Wav => ".wav",
        AudioFormat.Aiff => ".aiff",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown audio format."),
    };

    public static string GetDisplayName(AudioFormat format) => format switch
    {
        AudioFormat.Mp3 => "MP3",
        AudioFormat.Aac => "AAC (M4A)",
        AudioFormat.Opus => "Opus",
        AudioFormat.Flac => "FLAC",
        AudioFormat.Alac => "ALAC",
        AudioFormat.Wav => "WAV",
        AudioFormat.Aiff => "AIFF",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown audio format."),
    };

    public static bool SupportsBitDepth(AudioFormat format) =>
        format is AudioFormat.Flac or AudioFormat.Alac or AudioFormat.Wav or AudioFormat.Aiff;
}

/// <summary>
/// Encoder and processing options for one audio job. Trimming and every filter are optional; the
/// builder validates the combination before it produces argv.
/// </summary>
public sealed record AudioSettings
{
    public AudioFormat Format { get; init; } = AudioFormat.Mp3;

    public AudioBitrateMode BitrateMode { get; init; } = AudioBitrateMode.Constant;

    public int BitrateKbps { get; init; } = 192;

    /// <summary>MP3 scale 0 (best) to 9 (smallest). Other codecs map it onto their own VBR control.</summary>
    public int VbrQuality { get; init; } = 2;

    public int? SampleRate { get; init; }

    /// <summary>Output channel count. <c>2</c> also downmixes a 5.1 source to stereo.</summary>
    public int? Channels { get; init; }

    public int? BitDepth { get; init; }

    public AudioTrim? Trim { get; init; }

    public AudioProcessingSettings Processing { get; init; } = new();

    public AudioLoudnessSettings Loudness { get; init; } = new();

    public void Validate()
    {
        if (!Enum.IsDefined(Format))
        {
            throw new ArgumentOutOfRangeException(nameof(Format), Format, "Unknown audio format.");
        }

        if (!Enum.IsDefined(BitrateMode))
        {
            throw new ArgumentOutOfRangeException(nameof(BitrateMode), BitrateMode, "Unknown bitrate mode.");
        }

        if (BitrateKbps is < 8 or > 1536)
        {
            throw new ArgumentOutOfRangeException(nameof(BitrateKbps), BitrateKbps, "Bitrate must be between 8 and 1536 kbps.");
        }

        if (VbrQuality is < 0 or > 9)
        {
            throw new ArgumentOutOfRangeException(nameof(VbrQuality), VbrQuality, "VBR quality must be between 0 and 9.");
        }

        if (SampleRate is { } sampleRate && sampleRate is < 1000 or > 768000)
        {
            throw new ArgumentOutOfRangeException(nameof(SampleRate), sampleRate, "Sample rate must be between 1000 and 768000 Hz.");
        }

        if (Channels is { } channels && channels is < 1 or > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(Channels), channels, "Channel count must be between 1 and 8.");
        }

        if (BitDepth is { } bitDepth && bitDepth is not (16 or 24 or 32))
        {
            throw new ArgumentOutOfRangeException(nameof(BitDepth), bitDepth, "Bit depth must be 16, 24 or 32.");
        }

        Trim?.Validate();
        Processing.Validate();
        Loudness.Validate();
    }
}

public sealed record AudioTrim(TimeSpan Start, TimeSpan? Duration = null)
{
    public void Validate()
    {
        if (Start < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(Start), Start, "Trim start must not be negative.");
        }

        if (Duration is { } duration && duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(Duration), duration, "Trim duration must be positive.");
        }
    }
}

public sealed record AudioEqualizerBand(int FrequencyHz, double GainDb, double Q = 1);

public sealed record AudioCompressorSettings(
    double ThresholdDb = -18,
    double Ratio = 3,
    double AttackMilliseconds = 10,
    double ReleaseMilliseconds = 200);

public sealed record AudioProcessingSettings
{
    public bool Denoise { get; init; }

    public double DenoiseNoiseReductionDb { get; init; } = 12;

    public double DenoiseNoiseFloorDb { get; init; } = -25;

    public int? HighPassHz { get; init; }

    public int? LowPassHz { get; init; }

    public IReadOnlyList<AudioEqualizerBand> EqualizerBands { get; init; } = [];

    public AudioCompressorSettings? Compressor { get; init; }

    public bool Limiter { get; init; }

    /// <summary>Linear peak ceiling for <c>alimiter</c>. The default is about -1 dBFS.</summary>
    public double LimiterLimit { get; init; } = 0.891;

    /// <summary>Playback speed factor; <c>1.25</c> plays 25% faster without changing pitch.</summary>
    public double? Tempo { get; init; }

    public TimeSpan? FadeIn { get; init; }

    public TimeSpan? FadeOut { get; init; }

    public void Validate()
    {
        if (Denoise && DenoiseNoiseReductionDb is < 0.1 or > 97)
        {
            throw new ArgumentOutOfRangeException(
                nameof(DenoiseNoiseReductionDb),
                DenoiseNoiseReductionDb,
                "Denoise noise reduction must be between 0.1 and 97 dB.");
        }

        if (Denoise && DenoiseNoiseFloorDb is < -80 or > -20)
        {
            throw new ArgumentOutOfRangeException(
                nameof(DenoiseNoiseFloorDb),
                DenoiseNoiseFloorDb,
                "Denoise noise floor must be between -80 and -20 dB.");
        }

        if (HighPassHz is { } highPass && highPass is < 1 or > 40000)
        {
            throw new ArgumentOutOfRangeException(nameof(HighPassHz), highPass, "High-pass frequency must be between 1 and 40000 Hz.");
        }

        if (LowPassHz is { } lowPass && lowPass is < 1 or > 40000)
        {
            throw new ArgumentOutOfRangeException(nameof(LowPassHz), lowPass, "Low-pass frequency must be between 1 and 40000 Hz.");
        }

        if (HighPassHz is { } high && LowPassHz is { } low && high >= low)
        {
            throw new ArgumentException("High-pass frequency must be below the low-pass frequency.");
        }

        foreach (var band in EqualizerBands)
        {
            if (band.FrequencyHz is < 1 or > 40000)
            {
                throw new ArgumentOutOfRangeException(nameof(band.FrequencyHz), band.FrequencyHz, "Equalizer frequency is out of range.");
            }

            if (band.GainDb is < -30 or > 30)
            {
                throw new ArgumentOutOfRangeException(nameof(band.GainDb), band.GainDb, "Equalizer gain must be between -30 and 30 dB.");
            }

            if (band.Q is < 0.1 or > 100)
            {
                throw new ArgumentOutOfRangeException(nameof(band.Q), band.Q, "Equalizer Q must be between 0.1 and 100.");
            }
        }

        if (Compressor is { } compressor)
        {
            if (compressor.ThresholdDb is < -60 or > 0)
            {
                throw new ArgumentOutOfRangeException(nameof(compressor.ThresholdDb), compressor.ThresholdDb, "Compressor threshold must be between -60 and 0 dB.");
            }

            if (compressor.Ratio is < 1 or > 20)
            {
                throw new ArgumentOutOfRangeException(nameof(compressor.Ratio), compressor.Ratio, "Compressor ratio must be between 1 and 20.");
            }

            if (compressor.AttackMilliseconds is < 0.01 or > 2000)
            {
                throw new ArgumentOutOfRangeException(nameof(compressor.AttackMilliseconds), compressor.AttackMilliseconds, "Compressor attack must be between 0.01 and 2000 ms.");
            }

            if (compressor.ReleaseMilliseconds is < 0.01 or > 9000)
            {
                throw new ArgumentOutOfRangeException(nameof(compressor.ReleaseMilliseconds), compressor.ReleaseMilliseconds, "Compressor release must be between 0.01 and 9000 ms.");
            }
        }

        if (Limiter && LimiterLimit is < 0.0625 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(LimiterLimit), LimiterLimit, "Limiter ceiling must be between 0.0625 and 1.");
        }

        if (Tempo is { } tempo && tempo is < 0.5 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(Tempo), tempo, "Tempo must be between 0.5 and 100.");
        }

        if (FadeIn is { } fadeIn && fadeIn <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(FadeIn), fadeIn, "Fade-in duration must be positive.");
        }

        if (FadeOut is { } fadeOut && fadeOut <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(FadeOut), fadeOut, "Fade-out duration must be positive.");
        }
    }
}

public sealed record AudioLoudnessSettings
{
    public AudioLoudnessMode Mode { get; init; } = AudioLoudnessMode.None;

    public AudioLoudnessPass Pass { get; init; } = AudioLoudnessPass.Single;

    public double TargetLoudnessLufs { get; init; } = -16;

    public double TruePeakDb { get; init; } = -1.5;

    public double LoudnessRangeLu { get; init; } = 11;

    public double PeakTargetDb { get; init; } = -1;

    public void Validate()
    {
        if (!Enum.IsDefined(Mode))
        {
            throw new ArgumentOutOfRangeException(nameof(Mode), Mode, "Unknown loudness mode.");
        }

        if (!Enum.IsDefined(Pass))
        {
            throw new ArgumentOutOfRangeException(nameof(Pass), Pass, "Unknown loudness pass.");
        }

        if (TargetLoudnessLufs is < -70 or > -5)
        {
            throw new ArgumentOutOfRangeException(nameof(TargetLoudnessLufs), TargetLoudnessLufs, "Target loudness must be between -70 and -5 LUFS.");
        }

        if (TruePeakDb is < -9 or > 0)
        {
            throw new ArgumentOutOfRangeException(nameof(TruePeakDb), TruePeakDb, "True peak must be between -9 and 0 dBTP.");
        }

        if (LoudnessRangeLu is < 1 or > 50)
        {
            throw new ArgumentOutOfRangeException(nameof(LoudnessRangeLu), LoudnessRangeLu, "Loudness range must be between 1 and 50 LU.");
        }

        if (PeakTargetDb is < -20 or > 0)
        {
            throw new ArgumentOutOfRangeException(nameof(PeakTargetDb), PeakTargetDb, "Peak target must be between -20 and 0 dB.");
        }
    }
}
