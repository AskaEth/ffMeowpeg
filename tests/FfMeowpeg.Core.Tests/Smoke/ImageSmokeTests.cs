using FfMeowpeg.Core.Image;
using FfMeowpeg.Core.Tests.SmokeSupport;
using Xunit.Abstractions;

namespace FfMeowpeg.Core.Tests.Smoke;

/// <summary>Real image jobs: metadata strip, still-image animations, frame sequences and palette reuse.</summary>
[Collection(SmokeCollection.Name)]
public sealed class ImageSmokeTests : SmokeTestBase
{
    public ImageSmokeTests(ITestOutputHelper output)
        : base(output)
    {
    }

    /// <summary>
    /// The app converts a GPS-tagged JPEG to PNG and then rewrites the PNG with
    /// <see cref="ImageMetadataStripper"/>. ffmpeg's encoder carries the EXIF into an <c>eXIf</c> chunk, so
    /// the case first proves the GPS metadata arrived and then that the strip removed it.
    /// </summary>
    [SmokeFact]
    public void PngStrip_RemovesGpsExifCarriedFromJpeg()
    {
        var source = Sources.GpsJpeg();
        Assert.True(
            ExifJpegInjector.HasGpsInfo(source),
            "测试源 JPEG 没有带上 GPS EXIF，无法证明剥离有效。");

        var output = WorkspacePath("stripped.png");
        var plan = new ImageJobBuilder().BuildStillImage(
            source,
            output,
            new ImageSettings { Format = ImageFormat.Png, Metadata = ImageMetadataPolicy.Strip });

        RunFfmpegOk("png-from-gps-jpeg", plan.Arguments);

        Assert.Equal(PngMetadataStripMode.All, plan.PngMetadataStrip);
        var beforeStrip = ImageMetadataStripper.ReadPngChunkTypes(output);
        Assert.Contains("eXIf", beforeStrip);
        Assert.Contains("IDAT", beforeStrip);

        Assert.True(
            ImageMetadataStripper.StripPng(output, plan.PngMetadataStrip!.Value),
            "PNG 中没有找到可剥离的元数据块。");

        var afterStrip = ImageMetadataStripper.ReadPngChunkTypes(output);
        Assert.DoesNotContain("eXIf", afterStrip);
        Assert.Contains("IEND", afterStrip);
        AssertReadable("png-decode", output);
    }

    /// <summary>A still image must become a non-empty animation; ffmpeg's webp demuxer only reads frame one.</summary>
    [SmokeTheory]
    [InlineData(ImageAnimatedFormat.Gif, "gif")]
    [InlineData(ImageAnimatedFormat.WebP, "webp")]
    [InlineData(ImageAnimatedFormat.Apng, "apng")]
    public void StillImage_BecomesNonEmptyAnimation(ImageAnimatedFormat format, string extension)
    {
        var source = Sources.StillPng();
        var output = WorkspacePath($"still-anim.{extension}");
        var settings = new AnimationSettings
        {
            Format = format,
            FrameRate = 15,
            Width = 320,
            StillImageDurationSeconds = 1,
        };

        var plan = new ImageJobBuilder().BuildAnimated(source, output, settings);
        RunFfmpegOk($"animate-{extension}", plan.Arguments);

        AssertFileNonEmpty($"animation-{extension}", output);
        using var document = ProbeJson($"probe-{extension}", output, "stream=codec_type,width,height");
        var video = FfprobeJson.RequireStream(document, "video");
        Assert.Equal(320, RequireNumber(video, "width"));
        Assert.Equal(240, RequireNumber(video, "height"));

        if (format != ImageAnimatedFormat.WebP)
        {
            using var counted = ProbeJson(
                $"count-{extension}",
                output,
                "stream=codec_type,nb_read_frames",
                countFrames: true);
            Assert.True(RequireNumber(FfprobeJson.RequireStream(counted, "video"), "nb_read_frames") > 1);
        }
    }

    [SmokeFact]
    public void FrameSequence_WritesEveryFrameStartingAtConfiguredNumber()
    {
        var source = Sources.Video(2);
        var directory = WorkspacePath("frames");
        Directory.CreateDirectory(directory);
        var pattern = Path.Combine(directory, "frame_%03d.png");
        var settings = new FrameSequenceSettings
        {
            FrameFormat = ImageFormat.Png,
            FrameRate = 2,
            StartNumber = 5,
            Width = 160,
        };

        var plan = new ImageJobBuilder().BuildFrameSequence(source, pattern, settings);
        RunFfmpegOk("frame-sequence", plan.Arguments);

        var frames = Directory.GetFiles(directory, "frame_*.png")
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(4, frames.Length);
        Assert.Equal("frame_005.png", Path.GetFileName(frames[0]));
        Assert.Equal("frame_008.png", Path.GetFileName(frames[^1]));

        using var document = ProbeJson("frame-size", frames[0], "stream=codec_type,width,height");
        var video = FfprobeJson.RequireStream(document, "video");
        Assert.Equal(160, RequireNumber(video, "width"));
        Assert.Equal(120, RequireNumber(video, "height"));
    }

    [SmokeFact]
    public void PaletteReuse_BuildsGifFromPrebuiltPalette()
    {
        var source = Sources.StillPng();
        var animation = new AnimationSettings
        {
            FrameRate = 15,
            Width = 320,
            PaletteColors = 64,
            StillImageDurationSeconds = 1,
        };

        var palette = WorkspacePath("palette.png");
        var palettePlan = new ImageJobBuilder().BuildPalette(source, palette, animation);
        RunFfmpegOk("palettegen", palettePlan.Arguments);
        AssertReadable("palette-png", palette);

        var gif = WorkspacePath("reuse.gif");
        var gifPlan = new ImageJobBuilder().BuildAnimated(
            source,
            gif,
            animation with
            {
                Format = ImageAnimatedFormat.Gif,
                PaletteMode = ImagePaletteMode.Reuse,
                PalettePath = palette,
            });
        RunFfmpegOk("palette-reuse", gifPlan.Arguments);

        AssertFileNonEmpty("reuse-gif", gif);
        using var document = ProbeJson(
            "reuse-probe",
            gif,
            "stream=codec_type,width,height,nb_read_frames",
            countFrames: true);
        var video = FfprobeJson.RequireStream(document, "video");
        Assert.Equal(320, RequireNumber(video, "width"));
        Assert.True(RequireNumber(video, "nb_read_frames") > 1);
    }
}
