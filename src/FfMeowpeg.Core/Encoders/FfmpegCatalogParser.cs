using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Encoders;

public static class FfmpegCatalogParser
{
    private static readonly string[] HardwareSuffixes = ["_nvenc", "_qsv", "_amf", "_vaapi"];

    public static IReadOnlyList<EncoderInfo> ParseEncoders(string output)
    {
        ArgumentNullException.ThrowIfNull(output);

        var encoders = new List<EncoderInfo>();
        var inTable = false;

        foreach (var rawLine in SplitLines(output))
        {
            if (!inTable)
            {
                inTable = rawLine.TrimStart().StartsWith("------", StringComparison.Ordinal);
                continue;
            }

            var line = rawLine.Trim();
            if (line.Length < 8)
            {
                continue;
            }

            var flags = line[..6];
            if (!IsEncoderFlags(flags))
            {
                continue;
            }

            var remainder = line[6..].TrimStart();
            var space = remainder.IndexOf(' ');
            var name = space < 0 ? remainder : remainder[..space];
            if (name.Length == 0)
            {
                continue;
            }

            var description = space < 0 ? string.Empty : remainder[(space + 1)..].Trim();
            encoders.Add(new EncoderInfo(
                name,
                description,
                MapEncoderKind(flags[0]),
                IsHardwareEncoder(name)));
        }

        return encoders;
    }

    public static IReadOnlyList<string> ParseFilters(string output)
    {
        ArgumentNullException.ThrowIfNull(output);

        var filters = new List<string>();
        var inTable = false;

        foreach (var rawLine in SplitLines(output))
        {
            if (!inTable)
            {
                inTable = rawLine.TrimStart().StartsWith("------", StringComparison.Ordinal);
                continue;
            }

            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var firstSpace = trimmed.IndexOf(' ');
            if (firstSpace <= 0)
            {
                continue;
            }

            var flags = trimmed[..firstSpace];
            if (!IsFilterFlags(flags))
            {
                continue;
            }

            var remainder = trimmed[(firstSpace + 1)..].TrimStart();
            var nameEnd = remainder.IndexOf(' ');
            var name = nameEnd < 0 ? remainder : remainder[..nameEnd];
            if (name.Length > 0)
            {
                filters.Add(name);
            }
        }

        return filters;
    }

    public static IReadOnlyList<string> ParseHardwareAccelerations(string output)
    {
        ArgumentNullException.ThrowIfNull(output);

        var methods = new List<string>();
        foreach (var rawLine in SplitLines(output))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.EndsWith(':') || line.Contains(' '))
            {
                continue;
            }

            methods.Add(line);
        }

        return methods;
    }

    private static IEnumerable<string> SplitLines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    private static bool IsEncoderFlags(string flags)
    {
        if (flags.Length != 6 || flags[0] is not ('V' or 'A' or 'S' or 'D'))
        {
            return false;
        }

        for (var index = 1; index < flags.Length; index++)
        {
            if (flags[index] is not ('.' or 'F' or 'S' or 'X' or 'B' or 'D'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsFilterFlags(string flags)
    {
        if (flags.Length is < 1 or > 3)
        {
            return false;
        }

        foreach (var character in flags)
        {
            if (character is not ('T' or 'S' or 'C' or '.'))
            {
                return false;
            }
        }

        return true;
    }

    private static MediaStreamKind MapEncoderKind(char flag) => flag switch
    {
        'V' => MediaStreamKind.Video,
        'A' => MediaStreamKind.Audio,
        'S' => MediaStreamKind.Subtitle,
        'D' => MediaStreamKind.Data,
        _ => MediaStreamKind.Unknown,
    };

    private static bool IsHardwareEncoder(string name) =>
        HardwareSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
}
