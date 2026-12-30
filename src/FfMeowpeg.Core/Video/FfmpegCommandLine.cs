using System.Text;

namespace FfMeowpeg.Core.Video;

/// <summary>Renders an argv list as copyable text for the command preview.</summary>
/// <remarks>
/// <para>This text is for display only. Jobs always run through
/// <c>ProcessStartInfo.ArgumentList</c> with <c>UseShellExecute = false</c> (see <c>ProcessRunner</c>), so each
/// argument reaches ffmpeg verbatim and no shell parses it. Never build the real command line from this
/// string.</para>
/// <para>Quoting follows the Windows argv rules (<c>CommandLineToArgvW</c>): arguments without whitespace or a
/// double quote stay bare, other arguments are wrapped in double quotes, backslashes are doubled only before
/// an embedded quote and before the closing quote, an embedded quote becomes <c>\"</c>, and the empty argument
/// is rendered as <c>""</c>. The result therefore round-trips through a Windows argv parser, including paths
/// that end in a backslash.</para>
/// <para>The text is not cmd.exe or PowerShell safe. A pasted line is parsed by the host shell, which expands
/// <c>%NAME%</c>, performs <c>!NAME!</c> delayed expansion and consumes <c>^</c>; neither quoting style escapes
/// those. That is a limitation of pasting, not of execution.</para>
/// </remarks>
public static class FfmpegCommandLine
{
    public static string ToDisplayString(IEnumerable<string> arguments, string executable = "ffmpeg")
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);

        return string.Join(" ", arguments.Prepend(executable).Select(Quote));
    }

    private static string Quote(string argument)
    {
        if (argument.Length == 0)
        {
            return "\"\"";
        }

        if (!NeedsQuotes(argument))
        {
            return argument;
        }

        var builder = new StringBuilder(argument.Length + 2);
        builder.Append('"');

        var backslashes = 0;
        foreach (var character in argument)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }

            if (character == '"')
            {
                builder.Append('\\', (backslashes * 2) + 1);
                builder.Append('"');
            }
            else
            {
                builder.Append('\\', backslashes);
                builder.Append(character);
            }

            backslashes = 0;
        }

        if (backslashes > 0)
        {
            builder.Append('\\', backslashes * 2);
        }

        builder.Append('"');
        return builder.ToString();
    }

    private static bool NeedsQuotes(string argument)
    {
        foreach (var character in argument)
        {
            if (character == '"' || char.IsWhiteSpace(character))
            {
                return true;
            }
        }

        return false;
    }
}
