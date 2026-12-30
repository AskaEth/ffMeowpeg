using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Image;

namespace FfMeowpeg.Core.Tests.Image;

public sealed class ImageJobBuilderTests
{
    private readonly ImageJobBuilder builder = new();

    [Fact]
    public void StillJpeg_BuildsCompleteArgvWithFiltersAndUpdate()
    {
        var settings = new ImageSettings
        {
            Format = ImageFormat.Jpeg,
            Quality = 90,
            Crop = new ImageCrop(10, 10, 300, 180),
            RotationDegrees = 90,
            Resize = new ImageResize(Width: 640),
            Metadata = ImageMetadataPolicy.Preserve,
        };

        var plan = builder.BuildStillImage(@"C:\Media\photo.png", @"C:\Media\out\photo.jpg", settings);

        Assert.Equal(ImageJobKind.StillImage, plan.Kind);
        Assert.Equal(MediaKind.Image, plan.Definition.MediaKind);
        Assert.Equal(@"C:\Media\photo.png", plan.Definition.InputPath);
        Assert.Equal(@"C:\Media\out\photo.jpg", plan.Definition.OutputPath);
        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"C:\Media\photo.png",
                "-vf", "transpose=1,crop=300:180:10:10,scale=640:-2:flags=lanczos",
                "-map_metadata", "0",
                "-c:v", "mjpeg", "-q:v", "2", "-pix_fmt", "yuvj420p",
                "-frames:v", "1",
                "-update", "1",
                "-f", "image2",
                @"C:\Media\out\photo.jpg",
            },
            plan.Arguments);
        Assert.Equal(plan.Arguments.ToArray(), plan.Definition.Arguments.ToArray());
    }

    [Fact]
    public void StillWebP_UsesLibwebpQualityAndWebpMuxer()
    {
        var settings = new ImageSettings
        {
            Format = ImageFormat.WebP,
            Quality = 85,
        };

        var plan = builder.BuildStillImage(@"C:\Media\photo.png", @"C:\Media\out\photo.webp", settings);

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"C:\Media\photo.png",
                "-map_metadata", "0",
                "-c:v", "libwebp", "-quality", "85", "-compression_level", "6",
                "-frames:v", "1",
                "-update", "1",
                "-f", "webp",
                @"C:\Media\out\photo.webp",
            },
            plan.Arguments);
    }

    [Fact]
    public void StillAvif_UsesStillPictureModeAndMappedCrf()
    {
        var settings = new ImageSettings
        {
            Format = ImageFormat.Avif,
            Quality = 80,
            ChromaSubsampling = ImageChromaSubsampling.Yuv444,
        };

        var plan = builder.BuildStillImage(@"C:\Media\photo.png", @"C:\Media\out\photo.avif", settings);

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"C:\Media\photo.png",
                "-map_metadata", "0",
                "-c:v", "libaom-av1", "-still-picture", "1", "-crf", "13", "-cpu-used", "6",
                "-pix_fmt", "yuv444p",
                "-frames:v", "1",
                "-update", "1",
                "-f", "avif",
                @"C:\Media\out\photo.avif",
            },
            plan.Arguments);
    }

    [Fact]
    public void AnimatedGif_GeneratesPaletteInsideTheRun()
    {
        var settings = new AnimationSettings
        {
            Format = ImageAnimatedFormat.Gif,
            FrameRate = 12,
            Width = 480,
            PaletteColors = 128,
            LoopCount = 0,
        };

        var plan = builder.BuildAnimated(@"C:\Media\clip.mp4", @"C:\Media\out\clip.gif", settings);

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"C:\Media\clip.mp4",
                "-vf",
                "fps=12,scale=480:-2:flags=lanczos,split[a][b];"
                + "[a]palettegen=stats_mode=diff:max_colors=128[p];"
                + "[b][p]paletteuse=dither=bayer:bayer_scale=5",
                "-map_metadata", "0",
                "-c:v", "gif", "-loop", "0",
                "-f", "gif",
                @"C:\Media\out\clip.gif",
            },
            plan.Arguments);
    }

    [Fact]
    public void FrameSequence_WritesNumberedPngFrames()
    {
        var settings = new FrameSequenceSettings
        {
            FrameFormat = ImageFormat.Png,
            FrameRate = 15,
            Width = 640,
            StartNumber = 1,
        };

        var plan = builder.BuildFrameSequence(
            @"C:\Media\clip.mp4",
            @"C:\Media\out\frames\f_%05d.png",
            settings);

        Assert.Equal(ImageJobKind.FrameSequence, plan.Kind);
        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"C:\Media\clip.mp4",
                "-vf", "fps=15,scale=640:-2:flags=lanczos",
                "-map_metadata", "0",
                "-c:v", "png", "-compression_level", "9",
                "-start_number", "1",
                "-f", "image2",
                @"C:\Media\out\frames\f_%05d.png",
            },
            plan.Arguments);
    }

    [Fact]
    public void SequenceVideo_BuildsMp4FromNumberedFrames()
    {
        var settings = new SequenceVideoSettings
        {
            Format = ImageSequenceVideoFormat.Mp4,
            FrameRate = 30,
            Crf = 20,
        };

        var plan = builder.BuildSequenceVideo(
            @"C:\Media\frames\f_%05d.png",
            @"C:\Media\out\clip.mp4",
            settings);

        Assert.Equal(ImageJobKind.SequenceVideo, plan.Kind);
        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-framerate", "30", "-i", @"C:\Media\frames\f_%05d.png",
                "-map_metadata", "0",
                "-c:v", "libx264", "-preset", "medium", "-crf", "20", "-pix_fmt", "yuv420p",
                "-f", "mp4",
                @"C:\Media\out\clip.mp4",
            },
            plan.Arguments);
    }

    [Fact]
    public void AnimatedGif_ReusesPaletteFromASecondInput()
    {
        var settings = new AnimationSettings
        {
            Format = ImageAnimatedFormat.Gif,
            FrameRate = 10,
            PaletteMode = ImagePaletteMode.Reuse,
            PalettePath = @"C:\Media\out\palette.png",
        };

        var plan = builder.BuildAnimated(@"C:\Media\clip.mp4", @"C:\Media\out\clip.gif", settings);

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"C:\Media\clip.mp4",
                "-i", @"C:\Media\out\palette.png",
                "-filter_complex",
                "[0:v]fps=10[x];[x][1:v]paletteuse=dither=bayer:bayer_scale=5[out]",
                "-map", "[out]",
                "-map_metadata", "0",
                "-c:v", "gif", "-loop", "0",
                "-f", "gif",
                @"C:\Media\out\clip.gif",
            },
            plan.Arguments);
    }

    [Fact]
    public void BuildPalette_ProducesASinglePng()
    {
        var settings = new AnimationSettings
        {
            FrameRate = 12,
            Width = 480,
            PaletteColors = 64,
        };

        var plan = builder.BuildPalette(@"C:\Media\clip.mp4", @"C:\Media\out\palette.png", settings);

        Assert.Equal(ImageJobKind.Palette, plan.Kind);
        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-i", @"C:\Media\clip.mp4",
                "-vf", "fps=12,scale=480:-2:flags=lanczos,palettegen=stats_mode=diff:max_colors=64",
                "-map_metadata", "-1",
                "-frames:v", "1",
                "-c:v", "png",
                "-update", "1",
                "-f", "image2",
                @"C:\Media\out\palette.png",
            },
            plan.Arguments);
    }

    [Fact]
    public void StillImage_RejectsProgressiveWithAReason()
    {
        var settings = new ImageSettings { Format = ImageFormat.Jpeg, Progressive = true };

        var exception = Assert.Throws<NotSupportedException>(
            () => builder.BuildStillImage(@"C:\Media\photo.png", @"C:\Media\out\photo.jpg", settings));

        Assert.Contains("渐进式", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void StillImage_RejectsUnsupportedChromaSubsampling()
    {
        var webp = new ImageSettings
        {
            Format = ImageFormat.WebP,
            ChromaSubsampling = ImageChromaSubsampling.Yuv444,
        };
        Assert.Throws<NotSupportedException>(
            () => builder.BuildStillImage(@"C:\Media\photo.png", @"C:\Media\out\photo.webp", webp));

        var png = new ImageSettings
        {
            Format = ImageFormat.Png,
            ChromaSubsampling = ImageChromaSubsampling.Yuv420,
        };
        Assert.Throws<NotSupportedException>(
            () => builder.BuildStillImage(@"C:\Media\photo.png", @"C:\Media\out\photo.png", png));
    }

    [Fact]
    public void StillImage_WritesDpiOnlyForFormatsThatSupportIt()
    {
        var png = builder.BuildStillImage(
            @"C:\Media\photo.png",
            @"C:\Media\out\photo.png",
            new ImageSettings { Format = ImageFormat.Png, Dpi = 300 });

        Assert.Contains("-dpi", png.Arguments);
        Assert.Equal("300", png.Arguments[Array.IndexOf(png.Arguments.ToArray(), "-dpi") + 1]);

        var jpeg = new ImageSettings { Format = ImageFormat.Jpeg, Dpi = 300 };
        Assert.Throws<NotSupportedException>(
            () => builder.BuildStillImage(@"C:\Media\photo.png", @"C:\Media\out\photo.jpg", jpeg));
    }

    [Fact]
    public void StillImage_StripsMetadataAndDisablesAutorotateWhenForced()
    {
        var plan = builder.BuildStillImage(
            @"C:\Media\photo.png",
            @"C:\Media\out\photo.jpg",
            new ImageSettings
            {
                Format = ImageFormat.Jpeg,
                ExifOrientation = ImageExifOrientation.Rotate90CounterClockwise,
                Metadata = ImageMetadataPolicy.Strip,
            });

        var arguments = plan.Arguments.ToArray();
        Assert.Equal("-noautorotate", arguments[Array.IndexOf(arguments, "-i") - 1]);
        Assert.Contains("-map_metadata", arguments);
        Assert.Equal("-1", arguments[Array.IndexOf(arguments, "-map_metadata") + 1]);
        Assert.Equal("transpose=2", arguments[Array.IndexOf(arguments, "-vf") + 1]);
    }

    [Fact]
    public void FrameSequence_RequiresAPrintfPlaceholder()
    {
        Assert.Throws<ArgumentException>(
            () => builder.BuildFrameSequence(
                @"C:\Media\clip.mp4",
                @"C:\Media\out\frames\frame.png",
                new FrameSequenceSettings()));
    }

    [Fact]
    public void AnimatedFromStillImage_LoopsTheImageForTheConfiguredDuration()
    {
        var settings = new AnimationSettings
        {
            Format = ImageAnimatedFormat.Gif,
            FrameRate = 10,
            StillImageDurationSeconds = 3,
        };

        var plan = builder.BuildAnimated(@"C:\Media\photo.png", @"C:\Media\out\photo.gif", settings);

        Assert.Equal(
            new[]
            {
                "-hide_banner", "-nostdin", "-y",
                "-progress", "pipe:1", "-nostats", "-stats_period", "0.5",
                "-stream_loop", "-1", "-t", "3", "-i", @"C:\Media\photo.png",
                "-vf",
                "fps=10,split[a][b];[a]palettegen=stats_mode=diff:max_colors=256[p];"
                + "[b][p]paletteuse=dither=bayer:bayer_scale=5",
                "-map_metadata", "0",
                "-c:v", "gif", "-loop", "0",
                "-f", "gif",
                @"C:\Media\out\photo.gif",
            },
            plan.Arguments);
    }

    [Fact]
    public void PaletteFromStillImage_LoopsTheImageToo()
    {
        var settings = new AnimationSettings
        {
            FrameRate = 10,
            StillImageDurationSeconds = 2,
        };

        var plan = builder.BuildPalette(@"C:\Media\photo.png", @"C:\Media\out\palette.png", settings);

        var arguments = plan.Arguments.ToArray();
        Assert.Equal("-stream_loop", arguments[Array.IndexOf(arguments, "-i") - 4]);
        Assert.Equal("-1", arguments[Array.IndexOf(arguments, "-i") - 3]);
        Assert.Equal("2", arguments[Array.IndexOf(arguments, "-i") - 1]);
    }

    [Fact]
    public void StillPngWithStrip_RequestsPostProcessing()
    {
        var plan = builder.BuildStillImage(
            @"C:\Media\photo.jpg",
            @"C:\Media\out\photo.png",
            new ImageSettings { Format = ImageFormat.Png, Metadata = ImageMetadataPolicy.Strip });

        Assert.Equal(PngMetadataStripMode.All, plan.PngMetadataStrip);
        Assert.Contains("-map_metadata", plan.Arguments);
        Assert.Equal("-1", plan.Arguments[Array.IndexOf(plan.Arguments.ToArray(), "-map_metadata") + 1]);
    }

    [Fact]
    public void StillPngWithForcedOrientation_RequestsPostProcessing()
    {
        var plan = builder.BuildStillImage(
            @"C:\Media\photo.jpg",
            @"C:\Media\out\photo.png",
            new ImageSettings
            {
                Format = ImageFormat.Png,
                ExifOrientation = ImageExifOrientation.Rotate90Clockwise,
            });

        Assert.Equal(PngMetadataStripMode.ExifOnly, plan.PngMetadataStrip);
    }

    [Fact]
    public void StillJpegWithoutExifWork_DoesNotRequestPostProcessing()
    {
        var plan = builder.BuildStillImage(
            @"C:\Media\photo.png",
            @"C:\Media\out\photo.jpg",
            new ImageSettings { Format = ImageFormat.Jpeg });

        Assert.Null(plan.PngMetadataStrip);
    }

    [Fact]
    public void JxlStripAndForcedOrientation_AreRejectedWithAReason()
    {
        var strip = new ImageSettings { Format = ImageFormat.Jxl, Metadata = ImageMetadataPolicy.Strip };
        var stripException = Assert.Throws<NotSupportedException>(
            () => builder.BuildStillImage(@"C:\Media\photo.jpg", @"C:\Media\out\photo.jxl", strip));
        Assert.Contains("无法移除", stripException.Message, StringComparison.Ordinal);

        var forced = new ImageSettings
        {
            Format = ImageFormat.Jxl,
            ExifOrientation = ImageExifOrientation.Ignore,
        };
        Assert.Throws<NotSupportedException>(
            () => builder.BuildStillImage(@"C:\Media\photo.jpg", @"C:\Media\out\photo.jxl", forced));
    }

    [Fact]
    public void CommandPreview_QuotesArgumentsWithSpaces()
    {
        var plan = builder.BuildStillImage(
            @"C:\Media\My Photo.png",
            @"C:\Media\out\My Photo.jpg",
            new ImageSettings());

        Assert.Contains("\"C:\\Media\\My Photo.png\"", plan.CommandPreview, StringComparison.Ordinal);
        Assert.Contains("-update 1", plan.CommandPreview, StringComparison.Ordinal);
    }
}
