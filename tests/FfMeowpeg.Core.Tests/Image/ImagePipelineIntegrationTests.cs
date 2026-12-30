using System.Buffers.Binary;
using System.Diagnostics;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Execution;
using FfMeowpeg.Core.Image;
using FfMeowpeg.Core.Media;
using FfMeowpeg.Core.Output;
using FfMeowpeg.Core.Tests.Tooling;
using Xunit.Abstractions;

namespace FfMeowpeg.Core.Tests.Image;

public sealed class FfmpegFactAttribute : FactAttribute
{
    public FfmpegFactAttribute()
    {
        if (TestToolLocator.Find() is null)
        {
            Skip = TestToolLocator.MissingToolchainSkip;
        }
    }
}

public sealed class FfmpegTheoryAttribute : TheoryAttribute
{
    public FfmpegTheoryAttribute()
    {
        if (TestToolLocator.Find() is null)
        {
            Skip = TestToolLocator.MissingToolchainSkip;
        }
    }
}

internal static class FfmpegLocator
{
    public static string Require() => TestToolLocator.Require().FfmpegPath;

    public static string Ffprobe => TestToolLocator.Require().FfprobePath;
}

/// <summary>
/// End-to-end checks against a real ffmpeg. A machine without ffmpeg reports these tests as skipped
/// (<see cref="FfmpegFactAttribute"/> sets the static skip reason at discovery time).
/// </summary>
public sealed class ImagePipelineIntegrationTests
{
    public ImagePipelineIntegrationTests(ITestOutputHelper output) =>
        output.WriteLine(TestToolLocator.Describe());

    [FfmpegFact]
    public void PngStrip_RemovesExifAndGpsWrittenByRealFfmpeg()
    {
        var ffmpeg = FfmpegLocator.Require();
        var directory = CreateTempDirectory();
        try
        {
            var jpeg = CreateGpsJpeg(ffmpeg, directory);
            var builder = new ImageJobBuilder();
            var png = Path.Combine(directory, "stripped.png");
            Run(
                ffmpeg,
                builder.BuildStillImage(
                    jpeg,
                    png,
                    new ImageSettings { Format = ImageFormat.Png, Metadata = ImageMetadataPolicy.Strip }).Arguments);

            Assert.Contains("eXIf", ImageMetadataStripper.ReadPngChunkTypes(png));
            Assert.Contains((ushort)0x8825, ReadPngExifTags(png));
            Assert.True(ImageMetadataStripper.StripPng(png, PngMetadataStripMode.All));

            var types = ImageMetadataStripper.ReadPngChunkTypes(png);
            Assert.DoesNotContain("eXIf", types);
            Assert.Empty(ReadPngExifTags(png));
            Assert.Contains("pHYs", types);
            Assert.Contains("IDAT", types);
            Assert.Contains("IEND", types);
            Assert.Equal((32u, 64u), ReadPngSize(png));
            Run(ffmpeg, ["-hide_banner", "-loglevel", "error", "-y", "-i", png, Path.Combine(directory, "check.bmp")]);

            var rotated = Path.Combine(directory, "rotated.png");
            Run(
                ffmpeg,
                builder.BuildStillImage(
                    jpeg,
                    rotated,
                    new ImageSettings
                    {
                        Format = ImageFormat.Png,
                        ExifOrientation = ImageExifOrientation.Rotate90Clockwise,
                    }).Arguments);

            Assert.Contains("eXIf", ImageMetadataStripper.ReadPngChunkTypes(rotated));
            Assert.Equal((ushort)6, ReadPngExifOrientation(rotated));
            Assert.True(ImageMetadataStripper.StripPng(rotated, PngMetadataStripMode.ExifOnly));
            Assert.DoesNotContain("eXIf", ImageMetadataStripper.ReadPngChunkTypes(rotated));
            Assert.Null(ReadPngExifOrientation(rotated));
            Assert.Equal((32u, 64u), ReadPngSize(rotated));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [FfmpegFact]
    public void TiffOutput_DoesNotCarryExifGpsOrOrientationTags()
    {
        var ffmpeg = FfmpegLocator.Require();
        var directory = CreateTempDirectory();
        try
        {
            var jpeg = CreateGpsJpeg(ffmpeg, directory);
            var tiff = Path.Combine(directory, "out.tif");
            Run(
                ffmpeg,
                new ImageJobBuilder().BuildStillImage(
                    jpeg,
                    tiff,
                    new ImageSettings { Format = ImageFormat.Tiff }).Arguments);

            var tags = ReadTiffFirstIfdTags(tiff);
            Assert.DoesNotContain((ushort)0x0112, tags);
            Assert.DoesNotContain((ushort)0x8769, tags);
            Assert.DoesNotContain((ushort)0x8825, tags);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [FfmpegTheory]
    [InlineData(ImageAnimatedFormat.Gif, ".gif")]
    [InlineData(ImageAnimatedFormat.WebP, ".webp")]
    [InlineData(ImageAnimatedFormat.Apng, ".png")]
    public void AnimatedFromStillImage_ProducesANonEmptyFile(ImageAnimatedFormat format, string extension)
    {
        var ffmpeg = FfmpegLocator.Require();
        var directory = CreateTempDirectory();
        try
        {
            var source = CreateStillPng(ffmpeg, directory);
            var output = Path.Combine(directory, "anim" + extension);
            var plan = new ImageJobBuilder().BuildAnimated(
                source,
                output,
                new AnimationSettings
                {
                    Format = format,
                    FrameRate = 10,
                    StillImageDurationSeconds = 1,
                });

            Run(ffmpeg, plan.Arguments);

            Assert.True(File.Exists(output));
            Assert.True(new FileInfo(output).Length > 0, $"{format} output is empty.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [FfmpegFact]
    public void FrameSequence_StripsExifAndGpsFromEveryPngFrame()
    {
        var ffmpeg = FfmpegLocator.Require();
        var directory = CreateTempDirectory();
        try
        {
            var jpeg = CreateGpsJpeg(ffmpeg, directory);
            var framesDirectory = Path.Combine(directory, "frames");
            Directory.CreateDirectory(framesDirectory);
            var pattern = Path.Combine(framesDirectory, "f_%03d.png");

            var plan = new ImageJobBuilder().BuildFrameSequence(
                jpeg,
                pattern,
                new FrameSequenceSettings
                {
                    FrameFormat = ImageFormat.Png,
                    FrameRate = 10,
                    StillImageDurationSeconds = 0.5,
                    Metadata = ImageMetadataPolicy.Strip,
                });
            Run(ffmpeg, plan.Arguments);

            var frames = Directory.GetFiles(framesDirectory, "f_*.png").OrderBy(path => path).ToList();
            Assert.NotEmpty(frames);
            foreach (var frame in frames)
            {
                Assert.Contains("eXIf", ImageMetadataStripper.ReadPngChunkTypes(frame));
                Assert.Contains((ushort)0x8825, ReadPngExifTags(frame));
            }

            Assert.Equal(frames.Count, ImageMetadataStripper.StripPngSequence(pattern, PngMetadataStripMode.All));
            foreach (var frame in frames)
            {
                Assert.DoesNotContain("eXIf", ImageMetadataStripper.ReadPngChunkTypes(frame));
                Assert.Empty(ReadPngExifTags(frame));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [FfmpegFact]
    public void SequenceVideoRename_StripsTheNewApngAndKeepsTheExistingFile()
    {
        var ffmpeg = FfmpegLocator.Require();
        var directory = CreateTempDirectory();
        try
        {
            var jpeg = CreateGpsJpeg(ffmpeg, directory);
            var framesDirectory = Path.Combine(directory, "frames");
            Directory.CreateDirectory(framesDirectory);
            var framesPattern = Path.Combine(framesDirectory, "f_%03d.png");
            Run(
                ffmpeg,
                new ImageJobBuilder().BuildFrameSequence(
                    jpeg,
                    framesPattern,
                    new FrameSequenceSettings
                    {
                        FrameFormat = ImageFormat.Png,
                        FrameRate = 10,
                        StillImageDurationSeconds = 0.3,
                        Metadata = ImageMetadataPolicy.Preserve,
                    }).Arguments);

            var outputDirectory = Path.Combine(directory, "out");
            Directory.CreateDirectory(outputDirectory);
            var existing = Path.Combine(outputDirectory, "sequence.png");
            File.WriteAllText(existing, "OLD");

            var target = ImageSequenceOutputPlanner.Plan(
                new OutputPlanner(),
                framesPattern,
                outputDirectory,
                "sequence",
                ".png",
                OutputConflictPolicy.Rename);
            Assert.Equal(Path.Combine(outputDirectory, "sequence (2).png"), target.OutputPath);
            Assert.Equal(OutputPlanAction.Write, target.Action);

            var plan = new ImageJobBuilder().BuildSequenceVideo(
                framesPattern,
                target.OutputPath,
                new SequenceVideoSettings
                {
                    Format = ImageSequenceVideoFormat.Apng,
                    FrameRate = 10,
                    Metadata = ImageMetadataPolicy.Strip,
                });
            Assert.Equal(PngMetadataStripMode.All, plan.PngMetadataStrip);
            Run(ffmpeg, plan.Arguments);

            Assert.Contains("eXIf", ImageMetadataStripper.ReadPngChunkTypes(target.OutputPath));
            Assert.True(ImageMetadataStripper.StripPng(target.OutputPath, PngMetadataStripMode.All));
            Assert.DoesNotContain("eXIf", ImageMetadataStripper.ReadPngChunkTypes(target.OutputPath));
            Assert.Equal("OLD", File.ReadAllText(existing));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [FfmpegFact]
    public async Task CoverArtVideo_IsClassifiedAsVideoAndAnimatesWithoutLoop()
    {
        var ffmpeg = FfmpegLocator.Require();
        var directory = CreateTempDirectory();
        try
        {
            var video = Path.Combine(directory, "v.mp4");
            Run(
                ffmpeg,
                [
                    "-hide_banner", "-loglevel", "error", "-y",
                    "-f", "lavfi", "-i", "testsrc=size=64x32:rate=10:duration=1",
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", video,
                ]);
            var cover = Path.Combine(directory, "cover.jpg");
            Run(
                ffmpeg,
                [
                    "-hide_banner", "-loglevel", "error", "-y",
                    "-f", "lavfi", "-i", "testsrc=size=32x32:rate=1",
                    "-frames:v", "1", cover,
                ]);
            var withCover = Path.Combine(directory, "vc.mp4");
            Run(
                ffmpeg,
                [
                    "-hide_banner", "-loglevel", "error", "-y",
                    "-i", video, "-i", cover,
                    "-map", "0", "-map", "1", "-c", "copy",
                    "-disposition:v:1", "attached_pic", withCover,
                ]);

            var probe = new FfprobeMediaProbe(
                new ProcessRunner(),
                FfmpegLocator.Ffprobe);
            var info = await probe.ProbeAsync(withCover);
            Assert.False(ImageInputClassifier.IsStillImage(info));

            var output = Path.Combine(directory, "cover.gif");
            var plan = new ImageJobBuilder().BuildAnimated(
                withCover,
                output,
                new AnimationSettings { FrameRate = 10, Width = 64 });
            Assert.DoesNotContain("-stream_loop", plan.Arguments);
            Run(ffmpeg, plan.Arguments);
            Assert.True(new FileInfo(output).Length > 0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [FfmpegFact]
    public async Task AvifStill_IsClassifiedAsStillAndHonoursTheRequestedDuration()
    {
        var ffmpeg = FfmpegLocator.Require();
        var directory = CreateTempDirectory();
        try
        {
            var source = CreateStillPng(ffmpeg, directory);
            var avif = Path.Combine(directory, "still.avif");
            Run(
                ffmpeg,
                [
                    "-hide_banner", "-loglevel", "error", "-y",
                    "-i", source, "-c:v", "libaom-av1", "-still-picture", "1",
                    "-crf", "20", "-f", "avif", avif,
                ]);

            var probe = new FfprobeMediaProbe(
                new ProcessRunner(),
                FfmpegLocator.Ffprobe);
            var info = await probe.ProbeAsync(avif);
            Assert.True(ImageInputClassifier.IsStillImage(info));

            var output = Path.Combine(directory, "avif.gif");
            var plan = new ImageJobBuilder().BuildAnimated(
                avif,
                output,
                new AnimationSettings { FrameRate = 10, StillImageDurationSeconds = 1 });
            Assert.Contains("-stream_loop", plan.Arguments);
            Run(ffmpeg, plan.Arguments);

            var frames = Capture(
                FfmpegLocator.Ffprobe,
                [
                    "-v", "error", "-count_frames", "-select_streams", "v:0",
                    "-show_entries", "stream=nb_read_frames", "-of", "default=nw=1", output,
                ]);
            var frameCount = ParseKeyInt(frames, "nb_read_frames");
            Assert.InRange(frameCount, 8, 12);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateGpsJpeg(string ffmpeg, string directory)
    {
        var jpeg = Path.Combine(directory, "gps.jpg");
        Run(
            ffmpeg,
            [
                "-hide_banner", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", "testsrc=size=64x32:rate=1",
                "-frames:v", "1", jpeg,
            ]);
        InjectExifOrientation6AndGps(jpeg);
        return jpeg;
    }

    private static string CreateStillPng(string ffmpeg, string directory)
    {
        var png = Path.Combine(directory, "still.png");
        Run(
            ffmpeg,
            [
                "-hide_banner", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", "testsrc=size=64x32:rate=1",
                "-frames:v", "1", png,
            ]);
        return png;
    }

    private static void InjectExifOrientation6AndGps(string jpegPath)
    {
        var data = File.ReadAllBytes(jpegPath);
        var tiff = new List<byte>();
        tiff.AddRange([0x49, 0x49, 0x2A, 0x00]);
        tiff.AddRange([0x08, 0x00, 0x00, 0x00]);
        tiff.AddRange([0x02, 0x00]);
        tiff.AddRange([0x12, 0x01]);
        tiff.AddRange([0x03, 0x00]);
        tiff.AddRange([0x01, 0x00, 0x00, 0x00]);
        tiff.AddRange([0x06, 0x00, 0x00, 0x00]);
        tiff.AddRange([0x25, 0x88]);
        tiff.AddRange([0x04, 0x00]);
        tiff.AddRange([0x01, 0x00, 0x00, 0x00]);
        tiff.AddRange([0x26, 0x00, 0x00, 0x00]);
        tiff.AddRange([0x00, 0x00, 0x00, 0x00]);
        tiff.AddRange([0x01, 0x00]);
        tiff.AddRange([0x01, 0x00]);
        tiff.AddRange([0x02, 0x00]);
        tiff.AddRange([0x02, 0x00, 0x00, 0x00]);
        tiff.AddRange([0x38, 0x00, 0x00, 0x00]);
        tiff.AddRange([0x00, 0x00, 0x00, 0x00]);
        tiff.AddRange([0x4E, 0x00]);

        var exif = new List<byte>([0x45, 0x78, 0x69, 0x66, 0x00, 0x00]);
        exif.AddRange(tiff);
        var segmentLength = exif.Count + 2;

        var result = new List<byte>(data.Length + exif.Count + 4);
        result.AddRange(data[0..2]);
        result.AddRange([0xFF, 0xE1, (byte)(segmentLength >> 8), (byte)segmentLength]);
        result.AddRange(exif);
        result.AddRange(data[2..]);
        File.WriteAllBytes(jpegPath, result.ToArray());
    }

    private static ushort[] ReadPngExifTags(string path)
    {
        var payload = ReadPngExifPayload(path);
        return payload is null ? [] : ReadTiffTags(payload);
    }

    private static byte[]? ReadPngExifPayload(string path)
    {
        var data = File.ReadAllBytes(path);
        var index = 8;
        while (index + 12 <= data.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(index, 4));
            var type = System.Text.Encoding.ASCII.GetString(data, index + 4, 4);
            if (type == "eXIf")
            {
                var payload = data.AsSpan(index + 8, length);
                if (payload.Length >= 6 && payload[..6].SequenceEqual("Exif\0\0"u8))
                {
                    payload = payload[6..];
                }

                return payload.ToArray();
            }

            index += 12 + length;
        }

        return null;
    }

    private static ushort[] ReadTiffTags(byte[] bytes)
    {
        var littleEndian = bytes[0] == 'I';
        var ifdOffset = (int)ReadTiffUInt32(bytes, 4, littleEndian);
        var count = ReadTiffUInt16(bytes, ifdOffset, littleEndian);
        var tags = new ushort[count];
        for (var index = 0; index < count; index++)
        {
            tags[index] = ReadTiffUInt16(bytes, ifdOffset + 2 + (index * 12), littleEndian);
        }

        return tags;
    }

    private static ushort? ReadPngExifOrientation(string path)
    {
        var payload = ReadPngExifPayload(path);
        if (payload is null || payload.Length < 8)
        {
            return null;
        }

        var littleEndian = payload[0] == 'I';
        var ifdOffset = (int)ReadTiffUInt32(payload, 4, littleEndian);
        var count = ReadTiffUInt16(payload, ifdOffset, littleEndian);
        for (var index = 0; index < count; index++)
        {
            var entry = ifdOffset + 2 + (index * 12);
            if (ReadTiffUInt16(payload, entry, littleEndian) == 0x0112)
            {
                return ReadTiffUInt16(payload, entry + 8, littleEndian);
            }
        }

        return null;
    }

    private static ushort ReadTiffUInt16(byte[] bytes, int offset, bool littleEndian) => littleEndian
        ? BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, 2))
        : BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset, 2));

    private static uint ReadTiffUInt32(byte[] bytes, int offset, bool littleEndian) => littleEndian
        ? BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4))
        : BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset, 4));

    private static (uint Width, uint Height) ReadPngSize(string path)
    {
        var data = File.ReadAllBytes(path);
        return (
            BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16, 4)),
            BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20, 4)));
    }

    private static ushort[] ReadTiffFirstIfdTags(string path)
    {
        var data = File.ReadAllBytes(path);
        return ReadTiffTags(data);
    }

    private static int ParseKeyInt(string output, string key)
    {
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Trim().Split('=', 2);
            if (parts.Length == 2
                && string.Equals(parts[0], key, StringComparison.Ordinal)
                && int.TryParse(parts[1], out var value))
            {
                return value;
            }
        }

        throw new InvalidOperationException($"ffprobe output did not contain {key}: {output}");
    }

    private static string Capture(string fileName, IReadOnlyList<string> arguments)
    {
        var (exitCode, stdout, stderr) = Start(fileName, arguments);
        Assert.True(exitCode == 0, $"{fileName} 退出码 {exitCode}：{stderr}");
        return stdout;
    }

    private static void Run(string ffmpeg, IReadOnlyList<string> arguments)
    {
        var (exitCode, _, stderr) = Start(ffmpeg, arguments);
        Assert.True(exitCode == 0, $"ffmpeg 退出码 {exitCode}：{stderr}");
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
        var directory = Path.Combine(Path.GetTempPath(), "ffmeowpeg-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
