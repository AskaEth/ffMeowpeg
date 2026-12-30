using System.Globalization;

namespace FfMeowpeg.Core.Execution;

/// <summary>
/// Collects ffmpeg command-line arguments as discrete argv elements so paths containing
/// spaces or quotes never have to be escaped by hand.
/// </summary>
public sealed class FfmpegArgumentsBuilder
{
    private readonly List<string> _arguments = [];

    public IReadOnlyList<string> Arguments => _arguments;

    public static FfmpegArgumentsBuilder Create() => new();

    public FfmpegArgumentsBuilder AddFlag(string option)
    {
        ValidateOptionName(option);
        _arguments.Add(option);
        return this;
    }

    public FfmpegArgumentsBuilder AddOption(string option, string value)
    {
        ValidateOptionName(option);
        ArgumentNullException.ThrowIfNull(value);
        _arguments.Add(option);
        _arguments.Add(value);
        return this;
    }

    public FfmpegArgumentsBuilder AddRawArguments(params string[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        foreach (var argument in arguments)
        {
            ArgumentNullException.ThrowIfNull(argument);
            _arguments.Add(argument);
        }

        return this;
    }

    public FfmpegArgumentsBuilder HideBanner() => AddFlag("-hide_banner");

    public FfmpegArgumentsBuilder NoStdin() => AddFlag("-nostdin");

    public FfmpegArgumentsBuilder OverwriteOutput() => AddFlag("-y");

    public FfmpegArgumentsBuilder LogLevel(string level) => AddOption("-loglevel", level);

    /// <summary>
    /// Adds the machine-readable progress protocol: one key=value block every
    /// <paramref name="statsPeriodSeconds"/> seconds on stdout, no stats on stderr.
    /// </summary>
    public FfmpegArgumentsBuilder WithProgress(double statsPeriodSeconds = 0.5, string progressPipe = "pipe:1")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(progressPipe);
        if (statsPeriodSeconds <= 0 || double.IsNaN(statsPeriodSeconds) || double.IsInfinity(statsPeriodSeconds))
        {
            throw new ArgumentOutOfRangeException(
                nameof(statsPeriodSeconds),
                statsPeriodSeconds,
                "FFmpeg rejects a non-positive stats period.");
        }

        AddOption("-progress", progressPipe);
        AddFlag("-nostats");
        return AddOption("-stats_period", statsPeriodSeconds.ToString("0.###", CultureInfo.InvariantCulture));
    }

    public FfmpegArgumentsBuilder AddInput(string path, Action<FfmpegInputOptions>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        configure?.Invoke(new FfmpegInputOptions(this));
        _arguments.Add("-i");
        _arguments.Add(path);
        return this;
    }

    public FfmpegArgumentsBuilder AddOutput(string path, Action<FfmpegOutputOptions>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        configure?.Invoke(new FfmpegOutputOptions(this));
        _arguments.Add(path);
        return this;
    }

    public IReadOnlyList<string> Build() => _arguments.ToArray();

    internal static string FormatSeconds(TimeSpan value) =>
        value.TotalSeconds.ToString("0.######", CultureInfo.InvariantCulture);

    private static void ValidateOptionName(string option)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(option);
        if (!option.StartsWith('-'))
        {
            throw new ArgumentException($"FFmpeg option '{option}' must start with '-'.", nameof(option));
        }

        if (option.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException($"FFmpeg option '{option}' must not contain whitespace.", nameof(option));
        }
    }
}

public sealed class FfmpegInputOptions
{
    private readonly FfmpegArgumentsBuilder _builder;

    internal FfmpegInputOptions(FfmpegArgumentsBuilder builder) => _builder = builder;

    public FfmpegInputOptions Format(string format) => Option("-f", format);

    public FfmpegInputOptions Seek(TimeSpan position)
    {
        if (position < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(position), position, "Seek position must not be negative.");
        }

        return Option("-ss", FfmpegArgumentsBuilder.FormatSeconds(position));
    }

    public FfmpegInputOptions Duration(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), duration, "Input duration must be positive.");
        }

        return Option("-t", FfmpegArgumentsBuilder.FormatSeconds(duration));
    }

    public FfmpegInputOptions FrameRate(string rate) => Option("-r", rate);

    public FfmpegInputOptions Option(string name, string value)
    {
        _builder.AddOption(name, value);
        return this;
    }

    public FfmpegInputOptions Flag(string name)
    {
        _builder.AddFlag(name);
        return this;
    }
}

public sealed class FfmpegOutputOptions
{
    private readonly FfmpegArgumentsBuilder _builder;

    internal FfmpegOutputOptions(FfmpegArgumentsBuilder builder) => _builder = builder;

    public FfmpegOutputOptions Format(string format) => Option("-f", format);

    public FfmpegOutputOptions VideoCodec(string codec) => Option("-c:v", codec);

    public FfmpegOutputOptions AudioCodec(string codec) => Option("-c:a", codec);

    public FfmpegOutputOptions SubtitleCodec(string codec) => Option("-c:s", codec);

    public FfmpegOutputOptions CopyVideo() => VideoCodec("copy");

    public FfmpegOutputOptions CopyAudio() => AudioCodec("copy");

    public FfmpegOutputOptions Preset(string preset) => Option("-preset", preset);

    public FfmpegOutputOptions Crf(int value)
    {
        if (value < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "CRF must not be negative.");
        }

        return Option("-crf", value.ToString(CultureInfo.InvariantCulture));
    }

    public FfmpegOutputOptions Cq(int value)
    {
        if (value < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "CQ must not be negative.");
        }

        return Option("-cq", value.ToString(CultureInfo.InvariantCulture));
    }

    public FfmpegOutputOptions VideoBitrate(string bitrate) => Option("-b:v", bitrate);

    public FfmpegOutputOptions AudioBitrate(string bitrate) => Option("-b:a", bitrate);

    public FfmpegOutputOptions PixelFormat(string pixelFormat) => Option("-pix_fmt", pixelFormat);

    public FfmpegOutputOptions Profile(string profile) => Option("-profile:v", profile);

    public FfmpegOutputOptions Map(string streamSpecifier) => Option("-map", streamSpecifier);

    public FfmpegOutputOptions VideoFilter(string filter) => Option("-vf", filter);

    public FfmpegOutputOptions AudioFilter(string filter) => Option("-af", filter);

    public FfmpegOutputOptions MovFlags(string flags) => Option("-movflags", flags);

    public FfmpegOutputOptions VideoTag(string tag) => Option("-tag:v", tag);

    public FfmpegOutputOptions FrameRate(string rate) => Option("-r", rate);

    public FfmpegOutputOptions Metadata(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        return Option("-metadata", $"{key}={value}");
    }

    public FfmpegOutputOptions Option(string name, string value)
    {
        _builder.AddOption(name, value);
        return this;
    }

    public FfmpegOutputOptions Flag(string name)
    {
        _builder.AddFlag(name);
        return this;
    }
}
