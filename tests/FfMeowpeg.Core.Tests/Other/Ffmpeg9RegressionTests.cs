using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FfMeowpeg.Core.Other;
using FfMeowpeg.Core.Tests.Tooling;
using Xunit.Abstractions;

namespace FfMeowpeg.Core.Tests.Other;

/// <summary>
/// Binary-level regression checks for issues that are open in the pinned ffmpeg 9.x build.
/// <see cref="Ffmpeg9FactAttribute"/> skips the cases at discovery unless a 9.x build is actually
/// located, so an older binary on <c>PATH</c> cannot produce a misleading green.
/// </summary>
public sealed class Ffmpeg9RegressionTests
{
    public Ffmpeg9RegressionTests(ITestOutputHelper output) =>
        output.WriteLine(TestToolLocator.Describe());

    [Ffmpeg9Fact]
    public void Mp4AudioAfterALeadingEmptyEdit_IsNotShortByMoreThanThatEdit()
    {
        // Upstream #26579: ffmpeg 9.x decodes ALAC/AAC audio short by the length of a leading
        // empty edit. The builder must keep the loss bounded to the edit itself (6 ms here).
        var tools = TestToolLocator.Require();
        var ffmpeg = tools.FfmpegPath;
        var ffprobe = tools.FfprobePath;
        var directory = CreateTempDirectory();
        try
        {
            var mp4 = Path.Combine(directory, "edit-list.mp4");
            Run(
                ffmpeg,
                [
                    "-hide_banner", "-nostdin", "-loglevel", "error", "-y",
                    "-itsoffset", "0.006",
                    "-f", "lavfi", "-i", "sine=f=1000:d=3:r=48000",
                    "-c:a", "alac", mp4,
                ]);

            const int expectedSamples = 3 * 48000;
            const int emptyEditSamples = 6 * 48; // 0.006 s at 48 kHz
            var honoured = DecodeSampleCount(ffmpeg, mp4, Path.Combine(directory, "honoured.s16"), ignoreEditList: false);
            Assert.InRange(honoured, expectedSamples - emptyEditSamples, expectedSamples);

            // Proves the muxed track really holds 3 s: only the edit list handling loses samples.
            var ignored = DecodeSampleCount(ffmpeg, mp4, Path.Combine(directory, "ignored.s16"), ignoreEditList: true);
            Assert.Equal(expectedSamples, ignored);

            var duration = Capture(
                ffprobe,
                [
                    "-v", "error", "-select_streams", "a:0",
                    "-show_entries", "stream=duration", "-of", "default=nw=1:nk=1", mp4,
                ]);
            Assert.Equal(3.0, double.Parse(duration.Trim(), CultureInfo.InvariantCulture), 2);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Ffmpeg9Fact]
    public void SubtitleMerge_CanBeProbedBackWithEveryTrackAndMetadata()
    {
        // Upstream #24379: the matroska muxer can write out-of-order subtitle clusters. At a
        // minimum the merged file must stay readable and keep every mapped track.
        var tools = TestToolLocator.Require();
        var ffmpeg = tools.FfmpegPath;
        var ffprobe = tools.FfprobePath;
        var directory = CreateTempDirectory();
        try
        {
            var first = Path.Combine(directory, "first.srt");
            var second = Path.Combine(directory, "second.srt");
            File.WriteAllText(
                first,
                "1\n00:00:00,500 --> 00:00:01,500\nfirst\n\n"
                + "2\n00:00:30,000 --> 00:00:31,000\nsparse\n");
            File.WriteAllText(
                second,
                "1\n00:00:05,000 --> 00:00:06,000\nsecond track\n\n"
                + "2\n00:01:00,000 --> 00:01:01,000\nlate\n");

            var merged = Path.Combine(directory, "merged.mkv");
            var plan = new SubtitleJobBuilder().BuildMerge(
                [
                    new SubtitleMergeTrack(first, 0, "chi", "Alpha"),
                    new SubtitleMergeTrack(second, 0, "eng", "Beta"),
                ],
                merged);
            Run(ffmpeg, plan.Arguments);

            var json = Capture(
                ffprobe,
                [
                    "-v", "error",
                    "-show_entries", "stream=index,codec_type,codec_name:stream_tags=language,title",
                    "-of", "json", merged,
                ]);
            using var document = JsonDocument.Parse(json);
            var streams = document.RootElement.GetProperty("streams").EnumerateArray().ToArray();
            Assert.Equal(2, streams.Length);
            var expected = new[] { ("chi", "Alpha"), ("eng", "Beta") };
            for (var index = 0; index < streams.Length; index++)
            {
                Assert.Equal("subtitle", streams[index].GetProperty("codec_type").GetString());
                Assert.Equal("subrip", streams[index].GetProperty("codec_name").GetString());
                var tags = streams[index].GetProperty("tags");
                Assert.Equal(expected[index].Item1, tags.GetProperty("language").GetString());
                Assert.Equal(expected[index].Item2, tags.GetProperty("title").GetString());
            }

            var packets = Capture(
                    ffprobe,
                    [
                        "-v", "error", "-select_streams", "s",
                        "-show_entries", "packet=stream_index,pts_time", "-of", "csv=p=0", merged,
                    ])
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split(','))
                .Select(parts => (Stream: parts[0], Pts: double.Parse(parts[1], CultureInfo.InvariantCulture)))
                .ToArray();
            Assert.Equal(4, packets.Length);
            foreach (var stream in packets.GroupBy(packet => packet.Stream))
            {
                Assert.Equal(2, stream.Count());
                var timestamps = stream.Select(packet => packet.Pts).ToArray();
                Assert.Equal(timestamps.Order(), timestamps);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Ffmpeg9Fact]
    public void LongAudioResample_DoesNotFail()
    {
        // Upstream #26670: the win64 swresample assembly keeps state below rsp, so a long
        // resample can corrupt its counters. A full-length run must still exit successfully.
        var ffmpeg = TestToolLocator.Require().FfmpegPath;
        Run(
            ffmpeg,
            [
                "-hide_banner", "-nostdin", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=1800",
                "-af",
                "aformat=sample_fmts=fltp:channel_layouts=stereo,aresample=16000,"
                + "aformat=sample_fmts=s16:channel_layouts=mono",
                "-f", "null", "-",
            ]);
    }

    private static int DecodeSampleCount(string ffmpeg, string input, string pcmPath, bool ignoreEditList)
    {
        var arguments = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-y" };
        if (ignoreEditList)
        {
            arguments.Add("-ignore_editlist");
            arguments.Add("1");
        }

        arguments.AddRange(["-i", input, "-map", "0:a:0", "-ac", "1", "-f", "s16le", pcmPath]);
        Run(ffmpeg, arguments);
        return (int)(new FileInfo(pcmPath).Length / 2);
    }

    private static string Capture(string fileName, IReadOnlyList<string> arguments)
    {
        var (exitCode, standardOutput, standardError) = Start(fileName, arguments);
        Assert.True(exitCode == 0, $"{fileName} 退出码 {exitCode}：{standardError}");
        return standardOutput;
    }

    private static void Run(string ffmpeg, IReadOnlyList<string> arguments)
    {
        var (exitCode, _, standardError) = Start(ffmpeg, arguments);
        Assert.True(exitCode == 0, $"ffmpeg 退出码 {exitCode}：{standardError}");
    }

    private static (int ExitCode, string StandardOutput, string StandardError) Start(
        string fileName,
        IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"{fileName} 无法启动。");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Task.WaitAll(stdout, stderr);
        return (process.ExitCode, stdout.Result, stderr.Result);
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ffmeowpeg-ffmpeg9-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
