using System.Text;
using FfMeowpeg.Core.Video;

namespace FfMeowpeg.Core.Tests.Video;

public sealed class FfmpegCommandLineTests
{
    [Fact]
    public void ArgumentsWithoutWhitespaceOrQuotes_StayBare()
    {
        var text = FfmpegCommandLine.ToDisplayString(["-i", "in.mp4", "-c:v", "libx265", "-crf", "23", "-y"]);

        Assert.Equal("ffmpeg -i in.mp4 -c:v libx265 -crf 23 -y", text);
    }

    [Fact]
    public void EmptyArgument_RendersAsEmptyQuotes()
    {
        var text = FfmpegCommandLine.ToDisplayString(["-metadata", "", "-y"]);

        Assert.Equal("ffmpeg -metadata \"\" -y", text);
        AssertRoundTrips("-metadata", "", "-y");
    }

    [Fact]
    public void TrailingBackslashInQuotedArgument_IsDoubledBeforeClosingQuote()
    {
        var text = FfmpegCommandLine.ToDisplayString([@"C:\My Videos\"]);

        Assert.Equal("ffmpeg \"C:\\My Videos\\\\\"", text);
        AssertRoundTrips(@"C:\My Videos\");
    }

    [Fact]
    public void TrailingBackslashWithoutQuotes_StaysBare()
    {
        var text = FfmpegCommandLine.ToDisplayString([@"C:\dir\"]);

        Assert.Equal("ffmpeg C:\\dir\\", text);
        AssertRoundTrips(@"C:\dir\");
    }

    [Fact]
    public void EmbeddedQuote_IsBackslashEscaped()
    {
        var text = FfmpegCommandLine.ToDisplayString(["a\"b"]);

        Assert.Equal("ffmpeg \"a\\\"b\"", text);
        AssertRoundTrips("a\"b");
    }

    [Fact]
    public void BackslashBeforeEmbeddedQuote_IsDoubledAndQuoteEscaped()
    {
        var text = FfmpegCommandLine.ToDisplayString(["a\\\"b"]);

        Assert.Equal("ffmpeg \"a\\\\\\\"b\"", text);
        AssertRoundTrips("a\\\"b");
    }

    [Fact]
    public void QuotedArgumentEndingInBackslashAfterEmbeddedQuote_IsEscaped()
    {
        var text = FfmpegCommandLine.ToDisplayString(["a\"b\\"]);

        Assert.Equal("ffmpeg \"a\\\"b\\\\\"", text);
        AssertRoundTrips("a\"b\\");
    }

    [Fact]
    public void ExecutableWithSpaces_IsQuotedLikeAnyArgument()
    {
        const string executable = @"C:\Program Files\ffmpeg\ffmpeg.exe";
        var text = FfmpegCommandLine.ToDisplayString(["-version"], executable);

        Assert.Equal("\"C:\\Program Files\\ffmpeg\\ffmpeg.exe\" -version", text);
        Assert.Equal(
            new[] { executable, "-version" },
            SplitWindowsCommandLine(text));
    }

    [Theory]
    [InlineData(@"C:\dir\")]
    [InlineData(@"C:\My Videos\")]
    [InlineData(@"D:\Out\clip.part.mp4")]
    [InlineData(@"D:\Out dir\clip.part.mp4")]
    [InlineData(@"D:\输出 目录\剪辑.part.mp4")]
    [InlineData(@"a""b")]
    [InlineData("空格 路径")]
    [InlineData("中文 路径")]
    [InlineData("& | < > ^")]
    [InlineData("100%")]
    [InlineData("!PATH!")]
    [InlineData("tab\there")]
    [InlineData("line1\nline2")]
    [InlineData("key=value:\"quoted text\"")]
    [InlineData(@"C:\a\""b")]
    public void Argument_RoundTripsThroughWindowsArgv(string argument)
    {
        AssertRoundTrips("-i", argument, "-y");
    }

    [Fact]
    public void X265ParamsValueWithQuotes_RoundTrips()
    {
        AssertRoundTrips(
            "-x265-params",
            "keyint=250:min-keyint=25:\"bframes=4\"",
            "-i",
            @"D:\输入 视频\clip.part.mp4",
            "-y");
    }

    [Fact]
    public void VideoJobPreview_RoundTripsForOddPathsAndPartOutput()
    {
        var settings = new VideoSettings
        {
            Encoder = VideoEncoder.LibX264,
            Speed = VideoSpeed.Balanced,
            Quality = 23,
            Container = VideoContainer.Mp4,
            BitDepth = VideoBitDepthMode.Eight,
            Hdr = VideoHdrMode.Preserve,
            Audio = VideoAudioMode.Aac192,
        };

        var arguments = VideoJobBuilder.Build(
            @"D:\My Videos\输入 clip.mp4",
            @"D:\Out dir\clip.part.mp4",
            settings);

        AssertRoundTrips(arguments.ToArray());
    }

    private static void AssertRoundTrips(params string[] arguments)
    {
        var text = FfmpegCommandLine.ToDisplayString(arguments);
        var expected = new List<string> { "ffmpeg" };
        expected.AddRange(arguments);

        Assert.Equal(expected, SplitWindowsCommandLine(text));
    }

    /// <summary>
    /// Test-side port of the <c>CommandLineToArgvW</c> rules for arguments after <c>argv[0]</c>: space and tab
    /// separate arguments outside quotes, a quote toggles quoted mode, 2n backslashes followed by a quote
    /// produce n backslashes plus a delimiter quote, 2n+1 backslashes produce n backslashes plus a literal
    /// quote, and <c>""</c> inside quotes is a literal quote.
    /// </summary>
    private static List<string> SplitWindowsCommandLine(string commandLine)
    {
        var arguments = new List<string>();
        var index = 0;

        while (index < commandLine.Length)
        {
            while (index < commandLine.Length && IsSeparator(commandLine[index]))
            {
                index++;
            }

            if (index >= commandLine.Length)
            {
                break;
            }

            var argument = new StringBuilder();
            var inQuotes = false;

            while (index < commandLine.Length)
            {
                var character = commandLine[index];
                if (!inQuotes && IsSeparator(character))
                {
                    break;
                }

                if (character == '\\')
                {
                    var backslashes = 0;
                    while (index < commandLine.Length && commandLine[index] == '\\')
                    {
                        backslashes++;
                        index++;
                    }

                    if (index < commandLine.Length && commandLine[index] == '"')
                    {
                        argument.Append('\\', backslashes / 2);
                        if (backslashes % 2 != 0)
                        {
                            argument.Append('"');
                            index++;
                        }
                    }
                    else
                    {
                        argument.Append('\\', backslashes);
                    }

                    continue;
                }

                if (character == '"')
                {
                    if (inQuotes && index + 1 < commandLine.Length && commandLine[index + 1] == '"')
                    {
                        argument.Append('"');
                        index += 2;
                        continue;
                    }

                    inQuotes = !inQuotes;
                    index++;
                    continue;
                }

                argument.Append(character);
                index++;
            }

            arguments.Add(argument.ToString());
        }

        return arguments;
    }

    private static bool IsSeparator(char character) => character is ' ' or '\t';
}
