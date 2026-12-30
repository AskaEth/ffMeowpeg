using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Execution;

namespace FfMeowpeg.Core.Image;

public enum ImageJobKind
{
    StillImage,
    AnimatedImage,
    Palette,
    FrameSequence,
    SequenceVideo
}

public sealed record ImageJobPlan(
    ImageJobKind Kind,
    string InputPath,
    string OutputPath,
    IReadOnlyList<string> Arguments,
    JobDefinition Definition,
    PngMetadataStripMode? PngMetadataStrip = null)
{
    public string CommandPreview => ImageCommandLine.Format(Arguments);
}

/// <summary>
/// Builds argv lists for the image page. Every argument is a discrete element; the output path is always
/// the last element so <see cref="Jobs.JobQueue"/> can swap it for the planner's temporary path.
/// </summary>
public sealed class ImageJobBuilder
{
    private static readonly Regex SequencePlaceholder = new(
        "%0?\\d*d",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<ImageFormat> FrameSequenceFormats =
    [
        ImageFormat.Jpeg,
        ImageFormat.Png,
        ImageFormat.WebP,
        ImageFormat.Tiff,
        ImageFormat.Bmp,
        ImageFormat.Jxl,
    ];

    /// <summary>Single still image: adds <c>-update 1</c> and an explicit muxer so the queue's <c>.part</c> path still works.</summary>
    public ImageJobPlan BuildStillImage(string inputPath, string outputPath, ImageSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(settings);

        ValidateStillSettings(settings);
        var info = ImageFormatCatalog.Get(settings.Format);

        var builder = CreateBuilder();
        AddInput(builder, inputPath, settings.ExifOrientation);

        var filter = BuildStillFilter(settings);
        if (filter.Length > 0)
        {
            builder.AddOption("-vf", filter);
        }

        AddMetadata(builder, settings.Metadata);
        builder.AddOption("-c:v", info.Encoder);
        AddStillCodecOptions(builder, settings, info);
        if (settings.Dpi is { } dpi)
        {
            builder.AddOption("-dpi", dpi.ToString(CultureInfo.InvariantCulture));
        }

        builder.AddOption("-frames:v", "1");
        builder.AddOption("-update", "1");
        builder.AddOption("-f", info.Muxer);
        builder.AddOutput(outputPath);

        PngMetadataStripMode? pngStrip = null;
        if (settings.Format == ImageFormat.Png)
        {
            if (settings.Metadata == ImageMetadataPolicy.Strip)
            {
                pngStrip = PngMetadataStripMode.All;
            }
            else if (settings.ExifOrientation != ImageExifOrientation.Auto)
            {
                pngStrip = PngMetadataStripMode.ExifOnly;
            }
        }

        return Plan(ImageJobKind.StillImage, inputPath, outputPath, builder, MediaKind.Image, pngStrip);
    }

    /// <summary>Animated GIF/WebP/APNG from a video or a still image.</summary>
    public ImageJobPlan BuildAnimated(string inputPath, string outputPath, AnimationSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(settings);

        ValidateAnimationSettings(settings);

        var builder = CreateBuilder();
        AddInputWithOptionalStillLoop(builder, inputPath, settings.StillImageDurationSeconds);

        var chain = BuildAnimationChain(settings.FrameRate, settings.Width);
        var reusePalette = settings.Format == ImageAnimatedFormat.Gif
            && settings.PaletteMode == ImagePaletteMode.Reuse;

        if (reusePalette)
        {
            builder.AddInput(settings.PalettePath!);
            builder.AddOption(
                "-filter_complex",
                $"[0:v]{chain}[x];[x][1:v]paletteuse=dither=bayer:bayer_scale=5[out]");
            builder.AddOption("-map", "[out]");
        }
        else if (settings.Format == ImageAnimatedFormat.Gif)
        {
            builder.AddOption(
                "-vf",
                $"{chain},split[a][b];[a]palettegen=stats_mode=diff:max_colors={PaletteColorsText(settings)}[p];"
                + "[b][p]paletteuse=dither=bayer:bayer_scale=5");
        }
        else
        {
            builder.AddOption("-vf", chain);
        }

        AddMetadata(builder, settings.Metadata);

        switch (settings.Format)
        {
            case ImageAnimatedFormat.Gif:
                builder.AddOption("-c:v", "gif");
                builder.AddOption("-loop", settings.LoopCount.ToString(CultureInfo.InvariantCulture));
                builder.AddOption("-f", "gif");
                break;

            case ImageAnimatedFormat.WebP:
                builder.AddOption("-c:v", "libwebp_anim");
                builder.AddOption("-loop", settings.LoopCount.ToString(CultureInfo.InvariantCulture));
                if (settings.Lossless)
                {
                    builder.AddOption("-lossless", "1");
                }
                else
                {
                    builder.AddOption("-quality", settings.Quality.ToString(CultureInfo.InvariantCulture));
                }

                builder.AddOption("-f", "webp");
                break;

            case ImageAnimatedFormat.Apng:
                builder.AddOption("-c:v", "apng");
                builder.AddOption("-plays", settings.LoopCount.ToString(CultureInfo.InvariantCulture));
                builder.AddOption("-f", "apng");
                break;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(settings),
                    settings.Format,
                    "Unknown animated output format.");
        }

        builder.AddOutput(outputPath);
        var pngStrip = settings.Format == ImageAnimatedFormat.Apng
            && settings.Metadata == ImageMetadataPolicy.Strip
            ? PngMetadataStripMode.All
            : (PngMetadataStripMode?)null;
        return Plan(ImageJobKind.AnimatedImage, inputPath, outputPath, builder, MediaKind.Image, pngStrip);
    }

    /// <summary>Generates a palette PNG for later <see cref="ImagePaletteMode.Reuse"/> runs.</summary>
    public ImageJobPlan BuildPalette(string inputPath, string paletteOutputPath, AnimationSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(paletteOutputPath);
        ArgumentNullException.ThrowIfNull(settings);

        ValidateAnimationSettings(settings);

        var builder = CreateBuilder();
        AddInputWithOptionalStillLoop(builder, inputPath, settings.StillImageDurationSeconds);

        var chain = BuildAnimationChain(settings.FrameRate, settings.Width);
        builder.AddOption(
            "-vf",
            $"{chain},palettegen=stats_mode=diff:max_colors={PaletteColorsText(settings)}");
        builder.AddOption("-map_metadata", "-1");
        builder.AddOption("-frames:v", "1");
        builder.AddOption("-c:v", "png");
        builder.AddOption("-update", "1");
        builder.AddOption("-f", "image2");
        builder.AddOutput(paletteOutputPath);

        return Plan(ImageJobKind.Palette, inputPath, paletteOutputPath, builder, MediaKind.Image);
    }

    /// <summary>
    /// Splits a video (or an image) into a numbered frame sequence. The output path is an image2 pattern
    /// such as <c>frame_%05d.png</c>, so this plan must run through <see cref="Contracts.IProcessRunner"/>
    /// instead of the job queue, whose commit step only promotes a single output file.
    /// </summary>
    public ImageJobPlan BuildFrameSequence(string inputPath, string outputPattern, FrameSequenceSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPattern);
        ArgumentNullException.ThrowIfNull(settings);

        if (!SequencePlaceholder.IsMatch(outputPattern))
        {
            throw new ArgumentException(
                $"帧序列输出需要 printf 占位符（例如 frame_%05d.png），当前为“{outputPattern}”。",
                nameof(outputPattern));
        }

        if (!FrameSequenceFormats.Contains(settings.FrameFormat))
        {
            throw new ArgumentException(
                $"帧序列不支持 {settings.FrameFormat} 作为逐帧格式，请选择 JPG/PNG/WebP/TIFF/BMP/JXL。",
                nameof(settings));
        }

        ValidateFrameRate(settings.FrameRate);
        if (settings.StartNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), settings.StartNumber, "起始序号不能为负。");
        }

        if (settings.Width is { } width && width < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), width, "缩放宽度必须大于 0。");
        }

        if (settings.RotationDegrees is not (0 or 90 or 180 or 270))
        {
            throw new ArgumentOutOfRangeException(nameof(settings), settings.RotationDegrees, "旋转角度只能是 0/90/180/270。");
        }

        ValidateQuality(settings.Quality);
        var info = ImageFormatCatalog.Get(settings.FrameFormat);

        ValidateStillDuration(settings.StillImageDurationSeconds);

        var builder = CreateBuilder();
        AddInputWithOptionalStillLoop(builder, inputPath, settings.StillImageDurationSeconds);

        var filters = new List<string> { $"fps={RateText(settings.FrameRate)}" };
        if (settings.RotationDegrees != 0)
        {
            filters.Add(RotationFilter(settings.RotationDegrees));
        }

        if (settings.Crop is { } crop)
        {
            ValidateCrop(crop);
            filters.Add(CropFilter(crop));
        }

        if (settings.Width is { } targetWidth)
        {
            filters.Add($"scale={targetWidth}:-2:flags=lanczos");
        }

        builder.AddOption("-vf", string.Join(",", filters));
        AddMetadata(builder, settings.Metadata);
        builder.AddOption("-c:v", info.Encoder);

        switch (settings.FrameFormat)
        {
            case ImageFormat.Jpeg:
                builder.AddOption("-q:v", JpegQuantizer(settings.Quality));
                builder.AddOption("-pix_fmt", "yuvj420p");
                break;

            case ImageFormat.Png:
                builder.AddOption("-compression_level", "9");
                break;

            case ImageFormat.WebP:
                builder.AddOption("-quality", settings.Quality.ToString(CultureInfo.InvariantCulture));
                break;

            case ImageFormat.Jxl:
                builder.AddOption("-distance", JxlDistance(settings.Quality));
                break;

            case ImageFormat.Tiff:
                builder.AddOption("-compression_algo", "lzw");
                break;

            case ImageFormat.Bmp:
                break;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(settings),
                    settings.FrameFormat,
                    "Unsupported frame sequence format.");
        }

        builder.AddOption("-start_number", settings.StartNumber.ToString(CultureInfo.InvariantCulture));
        builder.AddOption("-f", "image2");
        builder.AddOutput(outputPattern);

        return Plan(ImageJobKind.FrameSequence, inputPath, outputPattern, builder, MediaKind.Image);
    }

    /// <summary>Assembles a numbered frame sequence into MP4, GIF, WebP or APNG.</summary>
    public ImageJobPlan BuildSequenceVideo(string inputPattern, string outputPath, SequenceVideoSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPattern);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(settings);

        if (!SequencePlaceholder.IsMatch(inputPattern))
        {
            throw new ArgumentException(
                $"帧序列输入需要 printf 占位符（例如 frame_%05d.png），当前为“{inputPattern}”。",
                nameof(inputPattern));
        }

        ValidateFrameRate(settings.FrameRate);
        if (settings.Width is { } width && width < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), width, "缩放宽度必须大于 0。");
        }

        if (settings.Crf is < 0 or > 51)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), settings.Crf, "CRF 必须在 0-51 之间。");
        }

        ValidateQuality(settings.Quality);
        ValidatePaletteSettings(settings.PaletteColors, settings.PaletteMode, settings.PalettePath);

        var builder = CreateBuilder();
        builder.AddInput(
            inputPattern,
            input => input.Option("-framerate", RateText(settings.FrameRate)));

        var scale = settings.Width is { } targetWidth ? $"scale={targetWidth}:-2:flags=lanczos" : null;

        switch (settings.Format)
        {
            case ImageSequenceVideoFormat.Mp4:
                if (scale is not null)
                {
                    builder.AddOption("-vf", scale);
                }

                AddMetadata(builder, settings.Metadata);
                builder.AddOption("-c:v", "libx264");
                builder.AddOption("-preset", "medium");
                builder.AddOption("-crf", settings.Crf.ToString(CultureInfo.InvariantCulture));
                builder.AddOption("-pix_fmt", "yuv420p");
                builder.AddOption("-f", "mp4");
                break;

            case ImageSequenceVideoFormat.Gif:
                AddSequenceAnimation(builder, settings, scale, "gif");
                break;

            case ImageSequenceVideoFormat.WebP:
                AddSequenceAnimation(builder, settings, scale, "webp");
                break;

            case ImageSequenceVideoFormat.Apng:
                AddSequenceAnimation(builder, settings, scale, "apng");
                break;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(settings),
                    settings.Format,
                    "Unknown sequence video format.");
        }

        builder.AddOutput(outputPath);
        var pngStrip = settings.Format == ImageSequenceVideoFormat.Apng
            && settings.Metadata == ImageMetadataPolicy.Strip
            ? PngMetadataStripMode.All
            : (PngMetadataStripMode?)null;
        return Plan(ImageJobKind.SequenceVideo, inputPattern, outputPath, builder, MediaKind.Image, pngStrip);
    }

    private void AddSequenceAnimation(
        FfmpegArgumentsBuilder builder,
        SequenceVideoSettings settings,
        string? scale,
        string format)
    {
        var reusePalette = format == "gif"
            && settings.PaletteMode == ImagePaletteMode.Reuse;

        var chain = scale ?? "null";
        if (reusePalette)
        {
            builder.AddInput(settings.PalettePath!);
            builder.AddOption("-filter_complex", $"[0:v]{chain}[x];[x][1:v]paletteuse=dither=bayer:bayer_scale=5[out]");
            builder.AddOption("-map", "[out]");
        }
        else if (format == "gif")
        {
            builder.AddOption(
                "-vf",
                $"{chain},split[a][b];[a]palettegen=stats_mode=diff:max_colors={settings.PaletteColors}[p];"
                + "[b][p]paletteuse=dither=bayer:bayer_scale=5");
        }
        else if (scale is not null)
        {
            builder.AddOption("-vf", scale);
        }

        AddMetadata(builder, settings.Metadata);

        switch (format)
        {
            case "gif":
                builder.AddOption("-c:v", "gif");
                builder.AddOption("-loop", settings.LoopCount.ToString(CultureInfo.InvariantCulture));
                builder.AddOption("-f", "gif");
                break;

            case "webp":
                builder.AddOption("-c:v", "libwebp_anim");
                builder.AddOption("-loop", settings.LoopCount.ToString(CultureInfo.InvariantCulture));
                if (settings.Lossless)
                {
                    builder.AddOption("-lossless", "1");
                }
                else
                {
                    builder.AddOption("-quality", settings.Quality.ToString(CultureInfo.InvariantCulture));
                }

                builder.AddOption("-f", "webp");
                break;

            case "apng":
                builder.AddOption("-c:v", "apng");
                builder.AddOption("-plays", settings.LoopCount.ToString(CultureInfo.InvariantCulture));
                builder.AddOption("-f", "apng");
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown animation format.");
        }
    }

    private static ImageJobPlan Plan(
        ImageJobKind kind,
        string inputPath,
        string outputPath,
        FfmpegArgumentsBuilder builder,
        MediaKind mediaKind,
        PngMetadataStripMode? pngMetadataStrip = null)
    {
        var arguments = builder.Build();
        var definition = new JobDefinition(mediaKind, inputPath, outputPath, arguments);
        return new ImageJobPlan(
            kind,
            inputPath,
            outputPath,
            arguments,
            definition,
            pngMetadataStrip);
    }

    private static FfmpegArgumentsBuilder CreateBuilder() =>
        FfmpegArgumentsBuilder.Create()
            .HideBanner()
            .NoStdin()
            .OverwriteOutput()
            .WithProgress();

    private static void AddInput(FfmpegArgumentsBuilder builder, string inputPath, ImageExifOrientation orientation)
    {
        var disableAutorotate = orientation != ImageExifOrientation.Auto;
        builder.AddInput(
            inputPath,
            input =>
            {
                if (disableAutorotate)
                {
                    input.Flag("-noautorotate");
                }
            });
    }

    private static void AddInputWithOptionalStillLoop(
        FfmpegArgumentsBuilder builder,
        string inputPath,
        double? stillImageDurationSeconds)
    {
        builder.AddInput(
            inputPath,
            input =>
            {
                if (stillImageDurationSeconds is { } duration)
                {
                    input.Option("-stream_loop", "-1");
                    input.Duration(TimeSpan.FromSeconds(duration));
                }
            });
    }

    private static void AddMetadata(FfmpegArgumentsBuilder builder, ImageMetadataPolicy metadata) =>
        builder.AddOption("-map_metadata", metadata == ImageMetadataPolicy.Preserve ? "0" : "-1");

    private static string BuildStillFilter(ImageSettings settings)
    {
        var filters = new List<string>();
        if (settings.ExifOrientation is not (ImageExifOrientation.Auto or ImageExifOrientation.Ignore or ImageExifOrientation.Normal))
        {
            filters.Add(ExifFilter(settings.ExifOrientation));
        }

        if (settings.RotationDegrees != 0)
        {
            filters.Add(RotationFilter(settings.RotationDegrees));
        }

        if (settings.Crop is { } crop)
        {
            filters.Add(CropFilter(crop));
        }

        if (settings.Resize is { } resize)
        {
            filters.Add(ResizeFilter(resize));
        }

        return string.Join(",", filters);
    }

    private static string ExifFilter(ImageExifOrientation orientation) => orientation switch
    {
        ImageExifOrientation.FlipHorizontal => "hflip",
        ImageExifOrientation.Rotate180 => "hflip,vflip",
        ImageExifOrientation.FlipVertical => "vflip",
        ImageExifOrientation.Transpose => "transpose=0",
        ImageExifOrientation.Rotate90Clockwise => "transpose=1",
        ImageExifOrientation.Transverse => "transpose=3",
        ImageExifOrientation.Rotate90CounterClockwise => "transpose=2",
        _ => throw new ArgumentOutOfRangeException(nameof(orientation), orientation, "Unsupported EXIF orientation."),
    };

    private static string RotationFilter(int degrees) => degrees switch
    {
        90 => "transpose=1",
        180 => "hflip,vflip",
        270 => "transpose=2",
        _ => throw new ArgumentOutOfRangeException(nameof(degrees), degrees, "Rotation must be 0, 90, 180 or 270."),
    };

    private static string CropFilter(ImageCrop crop) =>
        $"crop={crop.Width}:{crop.Height}:{crop.X}:{crop.Y}";

    private static string ResizeFilter(ImageResize resize)
    {
        if (resize.Percent is { } percent)
        {
            var factor = (percent / 100.0).ToString("0.####", CultureInfo.InvariantCulture);
            return resize.NoUpscale
                ? $"scale='min(iw*{factor},iw)':-2:flags=lanczos"
                : $"scale=iw*{factor}:-2:flags=lanczos";
        }

        var width = resize.Width;
        var height = resize.Height;
        if (width is null && height is null)
        {
            throw new ArgumentException("缩放需要宽度、高度或百分比中的至少一个。", nameof(resize));
        }

        if (width is not null && height is not null)
        {
            return resize.Fit switch
            {
                ImageFitMode.Fill =>
                    $"scale={width}:{height}:force_original_aspect_ratio=increase:flags=lanczos,"
                    + $"crop={width}:{height}",
                ImageFitMode.Stretch => $"scale={width}:{height}:flags=lanczos",
                _ => resize.NoUpscale
                    ? $"scale='min({width},iw)':'min({height},ih)':force_original_aspect_ratio=decrease:flags=lanczos"
                    : $"scale={width}:{height}:force_original_aspect_ratio=decrease:flags=lanczos",
            };
        }

        if (width is { } onlyWidth)
        {
            return resize.NoUpscale
                ? $"scale='min({onlyWidth},iw)':-2:flags=lanczos"
                : $"scale={onlyWidth}:-2:flags=lanczos";
        }

        var onlyHeight = height!.Value;
        return resize.NoUpscale
            ? $"scale=-2:'min({onlyHeight},ih)':flags=lanczos"
            : $"scale=-2:{onlyHeight}:flags=lanczos";
    }

    private static string BuildAnimationChain(double frameRate, int? width)
    {
        var chain = $"fps={RateText(frameRate)}";
        if (width is { } targetWidth)
        {
            chain += $",scale={targetWidth}:-2:flags=lanczos";
        }

        return chain;
    }

    private static void AddStillCodecOptions(
        FfmpegArgumentsBuilder builder,
        ImageSettings settings,
        ImageFormatInfo info)
    {
        switch (settings.Format)
        {
            case ImageFormat.Jpeg:
                builder.AddOption("-q:v", JpegQuantizer(settings.Quality));
                builder.AddOption("-pix_fmt", ChromaPixelFormat(settings.ChromaSubsampling, jpeg: true));
                break;

            case ImageFormat.Png:
                builder.AddOption("-compression_level", "9");
                break;

            case ImageFormat.WebP:
                if (settings.Lossless)
                {
                    builder.AddOption("-lossless", "1");
                }
                else
                {
                    builder.AddOption("-quality", settings.Quality.ToString(CultureInfo.InvariantCulture));
                }

                builder.AddOption("-compression_level", "6");
                if (!settings.Lossless && settings.ChromaSubsampling != ImageChromaSubsampling.Auto)
                {
                    builder.AddOption("-pix_fmt", "yuv420p");
                }

                break;

            case ImageFormat.Avif:
                builder.AddOption("-still-picture", "1");
                builder.AddOption("-crf", AvifCrf(settings.Quality));
                builder.AddOption("-cpu-used", "6");
                if (settings.ChromaSubsampling != ImageChromaSubsampling.Auto)
                {
                    builder.AddOption("-pix_fmt", ChromaPixelFormat(settings.ChromaSubsampling, jpeg: false));
                }

                break;

            case ImageFormat.Tiff:
                builder.AddOption("-compression_algo", "lzw");
                break;

            case ImageFormat.Bmp:
            case ImageFormat.Gif:
                break;

            case ImageFormat.Jxl:
                builder.AddOption("-distance", settings.Lossless ? "0" : JxlDistance(settings.Quality));
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(settings), settings.Format, "Unknown output format.");
        }

        if (settings.Dpi is not null && !info.SupportsDpi)
        {
            throw new NotSupportedException($"{info.DisplayName} 不支持写入 DPI。");
        }
    }

    private static string ChromaPixelFormat(ImageChromaSubsampling chroma, bool jpeg) =>
        (jpeg, chroma) switch
        {
            (true, ImageChromaSubsampling.Yuv422) => "yuvj422p",
            (true, ImageChromaSubsampling.Yuv444) => "yuvj444p",
            (true, _) => "yuvj420p",
            (false, ImageChromaSubsampling.Yuv422) => "yuv422p",
            (false, ImageChromaSubsampling.Yuv444) => "yuv444p",
            (false, _) => "yuv420p",
        };

    private static void ValidateStillSettings(ImageSettings settings)
    {
        var info = ImageFormatCatalog.Get(settings.Format);
        ValidateQuality(settings.Quality);

        if ((settings.Metadata == ImageMetadataPolicy.Strip
                || settings.ExifOrientation != ImageExifOrientation.Auto)
            && !info.CanStripExif)
        {
            throw new NotSupportedException(
                $"{info.DisplayName} 会写入 EXIF，但 ffmpeg 无法移除，因此无法执行“清除元数据”或强制方向。"
                + "请改用 PNG，或在自动方向下保留元数据。");
        }

        if (settings.Progressive)
        {
            throw new NotSupportedException(
                info.SupportsProgressive
                    ? $"{info.DisplayName} 的渐进式编码尚未接入。"
                    : $"当前 ffmpeg 构建的 {info.DisplayName} 编码器不支持渐进式编码"
                      + (info.Note is null ? "。" : $"（{info.Note}）"));
        }

        if (settings.Lossless && !info.SupportsLossless)
        {
            throw new NotSupportedException($"{info.DisplayName} 不支持无损输出。");
        }

        if (settings.ChromaSubsampling != ImageChromaSubsampling.Auto)
        {
            if (!info.SupportsChromaSubsampling)
            {
                throw new NotSupportedException($"{info.DisplayName} 不支持色度采样设置。");
            }

            if (settings.Format == ImageFormat.WebP && settings.ChromaSubsampling != ImageChromaSubsampling.Yuv420)
            {
                throw new NotSupportedException("WebP 编码器只接受 4:2:0 色度采样。");
            }
        }

        if (settings.Dpi is { } dpi)
        {
            if (!info.SupportsDpi)
            {
                throw new NotSupportedException($"{info.DisplayName} 不支持写入 DPI。");
            }

            if (dpi is < 1 or > 65535)
            {
                throw new ArgumentOutOfRangeException(nameof(settings), dpi, "DPI 必须在 1-65535 之间。");
            }
        }

        if (settings.RotationDegrees is not (0 or 90 or 180 or 270))
        {
            throw new ArgumentOutOfRangeException(nameof(settings), settings.RotationDegrees, "旋转角度只能是 0/90/180/270。");
        }

        if (settings.Crop is { } crop)
        {
            ValidateCrop(crop);
        }

        if (settings.Resize is { } resize)
        {
            if (resize.Percent is { } percent && percent is < 1 or > 1000)
            {
                throw new ArgumentOutOfRangeException(nameof(settings), percent, "缩放百分比必须在 1-1000 之间。");
            }

            if (resize.Percent is null && resize.Width is null && resize.Height is null)
            {
                throw new ArgumentException("缩放需要宽度、高度或百分比中的至少一个。", nameof(settings));
            }

            if (resize.Width is <= 0 || resize.Height is <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(settings), "缩放尺寸必须大于 0。");
            }
        }
    }

    private static void ValidateAnimationSettings(AnimationSettings settings)
    {
        ValidateFrameRate(settings.FrameRate);
        ValidateQuality(settings.Quality);
        ValidatePaletteSettings(settings.PaletteColors, settings.PaletteMode, settings.PalettePath);

        if (settings.Width is { } width && width < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), width, "缩放宽度必须大于 0。");
        }

        if (settings.LoopCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), settings.LoopCount, "循环次数不能为负。");
        }

        ValidateStillDuration(settings.StillImageDurationSeconds);

        if (settings.Lossless && settings.Format != ImageAnimatedFormat.WebP)
        {
            throw new NotSupportedException("只有 WebP 动图支持无损模式。");
        }
    }

    private static void ValidatePaletteSettings(int colors, ImagePaletteMode mode, string? palettePath)
    {
        if (colors is < 2 or > 256)
        {
            throw new ArgumentOutOfRangeException(nameof(colors), colors, "调色板颜色数必须在 2-256 之间。");
        }

        if (mode == ImagePaletteMode.Reuse && string.IsNullOrWhiteSpace(palettePath))
        {
            throw new ArgumentException("复用调色板需要先指定调色板文件。", nameof(palettePath));
        }
    }

    private static void ValidateStillDuration(double? stillDuration)
    {
        if (stillDuration is { } value
            && (value <= 0 || value > 3600 || double.IsNaN(value) || double.IsInfinity(value)))
        {
            throw new ArgumentOutOfRangeException(
                nameof(stillDuration),
                value,
                "静态图循环时长必须在 0-3600 秒之间。");
        }
    }

    private static void ValidateCrop(ImageCrop crop)
    {
        if (crop.Width < 1 || crop.Height < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(crop), "裁剪宽高必须大于 0。");
        }

        if (crop.X < 0 || crop.Y < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(crop), "裁剪起点不能为负。");
        }
    }

    private static void ValidateFrameRate(double frameRate)
    {
        if (frameRate is <= 0 or > 240 || double.IsNaN(frameRate) || double.IsInfinity(frameRate))
        {
            throw new ArgumentOutOfRangeException(nameof(frameRate), frameRate, "帧率必须在 0-240 之间。");
        }
    }

    private static void ValidateQuality(int quality)
    {
        if (quality is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(quality), quality, "质量必须在 1-100 之间。");
        }
    }

    private static string PaletteColorsText(AnimationSettings settings) =>
        Math.Clamp(settings.PaletteColors, 2, 256).ToString(CultureInfo.InvariantCulture);

    /// <summary>quality 90 maps to <c>-q:v 2</c>; quality 50 to 10; quality 1-100 stays inside 1-31.</summary>
    private static string JpegQuantizer(int quality) =>
        Math.Clamp((int)Math.Round((100 - quality) / 5.0, MidpointRounding.AwayFromZero), 1, 31)
            .ToString(CultureInfo.InvariantCulture);

    /// <summary>quality 100 maps to crf 0 (lossless-ish), quality 90 to 6, quality 50 to 32.</summary>
    private static string AvifCrf(int quality) =>
        Math.Clamp((int)Math.Round((100 - quality) * 0.63, MidpointRounding.AwayFromZero), 0, 63)
            .ToString(CultureInfo.InvariantCulture);

    /// <summary>quality 100 maps to distance 0 (lossless), quality 90 to 1, quality 50 to 5.</summary>
    private static string JxlDistance(int quality) =>
        ((100 - quality) / 10.0).ToString("0.###", CultureInfo.InvariantCulture);

    private static string RateText(double frameRate) =>
        frameRate.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>Renders argv as a readable command line for the UI preview (display only, never executed).</summary>
public static class ImageCommandLine
{
    public static string Format(IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var builder = new StringBuilder();
        foreach (var argument in arguments)
        {
            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            if (argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
            {
                builder.Append(argument);
                continue;
            }

            builder.Append('"').Append(argument.Replace("\"", "\\\"", StringComparison.Ordinal)).Append('"');
        }

        return builder.ToString();
    }
}
