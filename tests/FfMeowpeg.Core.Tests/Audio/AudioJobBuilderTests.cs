using FfMeowpeg.Core.Audio;

namespace FfMeowpeg.Core.Tests.Audio;

public sealed class AudioJobBuilderTests
{
    private static readonly string[] Prefix =
    [
        "-hide_banner", "-nostdin", "-y",
        "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
    ];

    private readonly AudioJobBuilder _builder = new();

    [Fact]
    public void BuildConversion_Mp3Vbr_ProducesCompleteArgv()
    {
        var input = Path.Combine("media", "in.wav");
        var output = Path.Combine("media", "out.mp3");

        var plan = _builder.BuildConversion(input, output, new AudioSettings
        {
            Format = AudioFormat.Mp3,
            BitrateMode = AudioBitrateMode.Variable,
            VbrQuality = 2,
            SampleRate = 44100,
            Channels = 2,
        });

        AssertPlan(
            [
                .. Prefix,
                "-i", input,
                "-map", "0:a:0", "-vn", "-c:a", "libmp3lame", "-q:a", "2",
                "-ar", "44100", "-ac", "2",
                output,
            ],
            plan);
    }

    [Fact]
    public void BuildConversion_Aac192_ProducesCompleteArgv()
    {
        var input = Path.Combine("media", "in.wav");
        var output = Path.Combine("media", "out.m4a");

        var plan = _builder.BuildConversion(input, output, new AudioSettings
        {
            Format = AudioFormat.Aac,
            BitrateMode = AudioBitrateMode.Constant,
            BitrateKbps = 192,
        });

        AssertPlan(
            [
                .. Prefix,
                "-i", input,
                "-map", "0:a:0", "-vn", "-c:a", "aac", "-b:a", "192k",
                output,
            ],
            plan);
    }

    [Fact]
    public void BuildConversion_OpusVbr_ProducesCompleteArgv()
    {
        var input = Path.Combine("media", "in.flac");
        var output = Path.Combine("media", "out.opus");

        var plan = _builder.BuildConversion(input, output, new AudioSettings
        {
            Format = AudioFormat.Opus,
            BitrateMode = AudioBitrateMode.Variable,
            BitrateKbps = 96,
        });

        AssertPlan(
            [
                .. Prefix,
                "-i", input,
                "-map", "0:a:0", "-vn", "-c:a", "libopus", "-b:a", "96k", "-vbr", "on",
                output,
            ],
            plan);
    }

    [Fact]
    public void BuildConversion_Flac24Bit_ProducesCompleteArgv()
    {
        var input = Path.Combine("media", "in.wav");
        var output = Path.Combine("media", "out.flac");

        var plan = _builder.BuildConversion(input, output, new AudioSettings
        {
            Format = AudioFormat.Flac,
            SampleRate = 48000,
            Channels = 2,
            BitDepth = 24,
        });

        AssertPlan(
            [
                .. Prefix,
                "-i", input,
                "-map", "0:a:0", "-vn", "-c:a", "flac", "-compression_level", "5",
                "-ar", "48000", "-ac", "2", "-sample_fmt", "s32", "-bits_per_raw_sample", "24",
                output,
            ],
            plan);
    }

    [Fact]
    public void BuildConversion_Alac24Bit_ProducesCompleteArgv()
    {
        var input = Path.Combine("media", "in.wav");
        var output = Path.Combine("media", "out.m4a");

        var plan = _builder.BuildConversion(input, output, new AudioSettings
        {
            Format = AudioFormat.Alac,
            BitDepth = 24,
        });

        AssertPlan(
            [
                .. Prefix,
                "-i", input,
                "-map", "0:a:0", "-vn", "-c:a", "alac", "-sample_fmt", "s32p", "-bits_per_raw_sample", "24",
                output,
            ],
            plan);
    }

    [Theory]
    [InlineData(16, "pcm_s16le")]
    [InlineData(24, "pcm_s24le")]
    [InlineData(32, "pcm_s32le")]
    public void BuildConversion_Wav_PicksPcmCodecByBitDepth(int bitDepth, string codec)
    {
        var plan = _builder.BuildConversion("in.wav", "out.wav", new AudioSettings
        {
            Format = AudioFormat.Wav,
            BitDepth = bitDepth,
        });

        Assert.Contains("-c:a", plan.Arguments);
        Assert.Contains(codec, plan.Arguments);
    }

    [Fact]
    public void BuildConversion_Aiff_PicksBigEndianPcmCodec()
    {
        var plan = _builder.BuildConversion("in.wav", "out.aiff", new AudioSettings
        {
            Format = AudioFormat.Aiff,
            BitDepth = 24,
        });

        Assert.Contains("pcm_s24be", plan.Arguments);
    }

    [Fact]
    public void BuildConversion_LoudnormSinglePass_ProducesCompleteArgv()
    {
        var input = Path.Combine("media", "in.wav");
        var output = Path.Combine("media", "out.m4a");

        var plan = _builder.BuildConversion(input, output, new AudioSettings
        {
            Format = AudioFormat.Aac,
            BitrateKbps = 192,
            Loudness = new AudioLoudnessSettings { Mode = AudioLoudnessMode.EbuR128 },
        });

        AssertPlan(
            [
                .. Prefix,
                "-i", input,
                "-map", "0:a:0", "-vn", "-c:a", "aac", "-b:a", "192k",
                "-af", "loudnorm=I=-16:TP=-1.5:LRA=11",
                output,
            ],
            plan);
    }

    [Fact]
    public void BuildConversion_LoudnormTwoPass_UsesMeasuredValues()
    {
        var analysis = new AudioLoudnessAnalysis(
            new LoudnormMeasurement("-20.1", "-2.3", "8.2", "-30.5", "0.3"));

        var plan = _builder.BuildConversion(
            "in.wav",
            "out.m4a",
            new AudioSettings
            {
                Format = AudioFormat.Aac,
                Loudness = new AudioLoudnessSettings
                {
                    Mode = AudioLoudnessMode.EbuR128,
                    Pass = AudioLoudnessPass.TwoPass,
                },
            },
            analysis: analysis);

        Assert.Contains(
            "loudnorm=I=-16:TP=-1.5:LRA=11:measured_I=-20.1:measured_TP=-2.3:measured_LRA=8.2:measured_thresh=-30.5:offset=0.3:linear=true",
            plan.Arguments);
    }

    [Fact]
    public void BuildConversion_PeakNormalization_AppliesMeasuredGain()
    {
        var plan = _builder.BuildConversion(
            "in.wav",
            "out.mp3",
            new AudioSettings
            {
                Loudness = new AudioLoudnessSettings { Mode = AudioLoudnessMode.Peak },
            },
            analysis: new AudioLoudnessAnalysis(PeakGainDb: 3.5));

        Assert.Contains("volume=3.5dB", plan.Arguments);
    }

    [Fact]
    public void BuildConversion_TrimAndFades_ProducesCompleteArgv()
    {
        var input = Path.Combine("media", "in.wav");
        var output = Path.Combine("media", "out.mp3");

        var plan = _builder.BuildConversion(input, output, new AudioSettings
        {
            Format = AudioFormat.Mp3,
            BitrateKbps = 192,
            Trim = new AudioTrim(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)),
            Processing = new AudioProcessingSettings
            {
                FadeIn = TimeSpan.FromSeconds(2),
                FadeOut = TimeSpan.FromSeconds(3),
            },
        });

        AssertPlan(
            [
                .. Prefix,
                "-ss", "5", "-t", "30", "-i", input,
                "-map", "0:a:0", "-vn", "-c:a", "libmp3lame", "-b:a", "192k",
                "-af", "afade=t=in:st=0:d=2,afade=t=out:st=27:d=3",
                output,
            ],
            plan);
    }

    [Fact]
    public void BuildConversion_FadeOutWithoutDuration_Throws()
    {
        var settings = new AudioSettings
        {
            Processing = new AudioProcessingSettings { FadeOut = TimeSpan.FromSeconds(2) },
        };

        Assert.Throws<InvalidOperationException>(() => _builder.BuildConversion("in.wav", "out.mp3", settings));
    }

    [Fact]
    public void BuildConversion_ProcessingChain_KeepsFilterOrder()
    {
        var plan = _builder.BuildConversion("in.wav", "out.mp3", new AudioSettings
        {
            Processing = new AudioProcessingSettings
            {
                Denoise = true,
                DenoiseNoiseReductionDb = 12,
                DenoiseNoiseFloorDb = -25,
                HighPassHz = 80,
                LowPassHz = 12000,
                EqualizerBands = [new AudioEqualizerBand(100, 3.5, 1)],
                Compressor = new AudioCompressorSettings(),
                Limiter = true,
                Tempo = 1.25,
            },
        });

        var filter = plan.Arguments[plan.Arguments.ToList().IndexOf("-af") + 1];
        Assert.Equal(
            "afftdn=nr=12:nf=-25,highpass=f=80,lowpass=f=12000,"
            + "equalizer=f=100:t=q:w=1:g=3.5,"
            + "acompressor=threshold=-18dB:ratio=3:attack=10:release=200,"
            + "alimiter=limit=0.891,atempo=1.25",
            filter);
    }

    [Fact]
    public void BuildConversion_Atempo_ProducesCompleteArgv()
    {
        var plan = _builder.BuildConversion("in.wav", "out.mp3", new AudioSettings
        {
            Processing = new AudioProcessingSettings { Tempo = 1.25 },
        });

        Assert.Contains("-af", plan.Arguments);
        Assert.Contains("atempo=1.25", plan.Arguments);
    }

    [Fact]
    public void BuildExtractAudio_MapsSelectedVideoStream()
    {
        var input = Path.Combine("media", "clip.mp4");
        var output = Path.Combine("media", "audio.m4a");

        var plan = _builder.BuildExtractAudio(input, output, new AudioSettings
        {
            Format = AudioFormat.Aac,
            BitrateKbps = 128,
        }, audioStreamIndex: 2);

        AssertPlan(
            [
                .. Prefix,
                "-i", input,
                "-map", "0:a:2", "-vn", "-c:a", "aac", "-b:a", "128k",
                output,
            ],
            plan);
    }

    [Fact]
    public void BuildMergeWithVideo_CopiesVideoAndEncodesAudio()
    {
        var video = Path.Combine("media", "clip.mp4");
        var audio = Path.Combine("media", "track.wav");
        var output = Path.Combine("media", "merged.mp4");

        var plan = _builder.BuildMergeWithVideo(video, audio, output, new AudioSettings
        {
            Format = AudioFormat.Aac,
            BitrateKbps = 192,
        });

        AssertPlan(
            [
                .. Prefix,
                "-i", video, "-i", audio,
                "-map", "0:v:0", "-map", "1:a:0", "-c:v", "copy", "-c:a", "aac", "-b:a", "192k",
                "-shortest",
                output,
            ],
            plan);
    }

    [Fact]
    public void BuildConcat_NormalizesInputsAndMapsFilterOutput()
    {
        var first = Path.Combine("media", "one.wav");
        var second = Path.Combine("media", "two.wav");
        var output = Path.Combine("media", "joined.mp3");

        var plan = _builder.BuildConcat([first, second], output, new AudioSettings
        {
            Format = AudioFormat.Mp3,
        });

        AssertPlan(
            [
                .. Prefix,
                "-i", first, "-i", second,
                "-filter_complex",
                "[0:a:0]aformat=sample_rates=48000:channel_layouts=stereo[s0];"
                + "[1:a:0]aformat=sample_rates=48000:channel_layouts=stereo[s1];"
                + "[s0][s1]concat=n=2:v=0:a=1[cat]",
                "-map", "[cat]", "-vn", "-c:a", "libmp3lame", "-b:a", "192k",
                output,
            ],
            plan);
    }

    [Fact]
    public void BuildSplit_SegmentMuxerResetsTimestampsWithValue()
    {
        var input = Path.Combine("media", "long.wav");
        var directory = Path.Combine("media", "segments");
        var pattern = Path.Combine(directory, "long-%03d.mp3");

        var plan = _builder.BuildSplit(
            input,
            directory,
            new AudioSettings { Format = AudioFormat.Mp3 },
            [TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)]);

        AssertPlan(
            [
                .. Prefix,
                "-i", input,
                "-map", "0:a:0", "-vn", "-c:a", "libmp3lame", "-b:a", "192k",
                // -reset_timestamps needs the value 1; a bare flag consumes the output pattern.
                "-f", "segment", "-segment_times", "30,60", "-reset_timestamps", "1",
                pattern,
            ],
            plan);
    }

    [Fact]
    public void BuildConversion_RejectsInvalidSettings()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _builder.BuildConversion(
            "in.wav", "out.mp3", new AudioSettings { BitrateKbps = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => _builder.BuildConversion(
            "in.wav", "out.mp3", new AudioSettings { Channels = 0 }));
        Assert.Throws<ArgumentException>(() => _builder.BuildConversion(
            "in.wav", "out.mp3",
            new AudioSettings
            {
                Processing = new AudioProcessingSettings { HighPassHz = 12000, LowPassHz = 80 },
            }));
        Assert.Throws<ArgumentOutOfRangeException>(() => _builder.BuildConversion(
            "in.wav", "out.mp3", new AudioSettings { Format = AudioFormat.Mp3, BitDepth = 20 }));
    }

    [Fact]
    public void BuildSplit_RejectsUnorderedSplitPoints()
    {
        Assert.Throws<ArgumentException>(() => _builder.BuildSplit(
            "in.wav",
            "segments",
            new AudioSettings(),
            [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10)]));
    }

    [Fact]
    public void BuildConversion_FadeOutWithTempo_UsesPostTempoTimeline()
    {
        var plan = _builder.BuildConversion("in.wav", "out.mp3", new AudioSettings
        {
            Trim = new AudioTrim(TimeSpan.Zero, TimeSpan.FromSeconds(30)),
            Processing = new AudioProcessingSettings
            {
                Tempo = 1.5,
                FadeOut = TimeSpan.FromSeconds(3),
            },
        });

        Assert.Contains("atempo=1.5,afade=t=out:st=17:d=3", plan.Arguments);
    }

    [Fact]
    public void BuildSilenceSplit_DerivesSegmentTimesFromSilenceMidpoints()
    {
        var input = Path.Combine("media", "long.wav");
        var directory = Path.Combine("media", "segments");
        var pattern = Path.Combine(directory, "long-%03d.mp3");

        var plan = _builder.BuildSilenceSplit(
            input,
            directory,
            new AudioSettings { Format = AudioFormat.Mp3 },
            [
                new AudioSilenceInterval(TimeSpan.FromSeconds(12.5), TimeSpan.FromSeconds(15)),
                new AudioSilenceInterval(TimeSpan.FromSeconds(88), null),
            ],
            totalDuration: TimeSpan.FromSeconds(100),
            minimumSilence: TimeSpan.FromSeconds(1));

        AssertPlan(
            [
                .. Prefix,
                "-i", input,
                "-map", "0:a:0", "-vn", "-c:a", "libmp3lame", "-b:a", "192k",
                // Silence-split shares the segment recipe: the timestamp reset needs its value.
                "-f", "segment", "-segment_times", "13.75,94", "-reset_timestamps", "1",
                pattern,
            ],
            plan);
    }

    [Fact]
    public void BuildSilenceSplit_WithoutLongSilence_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => _builder.BuildSilenceSplit(
            "in.wav",
            "segments",
            new AudioSettings(),
            [new AudioSilenceInterval(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10.2))],
            totalDuration: TimeSpan.FromSeconds(30),
            minimumSilence: TimeSpan.FromSeconds(1)));
    }

    private static void AssertPlan(string[] expectedArguments, AudioJobPlan plan)
    {
        Assert.Equal(expectedArguments, plan.Arguments);
        Assert.Equal(expectedArguments[^1], plan.OutputPath);
    }
}
