namespace FfMeowpeg.Core.Image;

public enum ImageFormat
{
    Jpeg,
    Png,
    WebP,
    Avif,
    Tiff,
    Bmp,
    Gif,
    Jxl
}

public enum ImageChromaSubsampling
{
    Auto,
    Yuv420,
    Yuv422,
    Yuv444
}

public enum ImageMetadataPolicy
{
    Preserve,
    Strip
}

/// <summary>
/// One still-image output format this ffmpeg build can actually write. Capability flags describe the
/// encoder knobs verified against the bundled 8.1.1 build, not what the format could support in theory.
/// </summary>
public sealed record ImageFormatInfo(
    ImageFormat Format,
    string Id,
    string Extension,
    string DisplayName,
    string Encoder,
    string Muxer,
    bool SupportsQuality,
    bool SupportsLossless,
    bool SupportsChromaSubsampling,
    bool SupportsDpi,
    bool SupportsProgressive,
    bool PreservesExif,
    bool CanStripExif,
    string? Note = null);

public sealed record ImageFormatRejection(string Id, string DisplayName, string Reason);

public sealed record ImageFormatResolution(ImageFormatInfo? Format, string? Rejection)
{
    public bool IsSupported => Format is not null;
}

/// <summary>
/// Resolves a user-facing format id or file extension. HEIC and ICO are listed as explicit rejections:
/// the bundled ffmpeg has no libheif, and its ICO muxer writes a corrupt 4-byte header.
/// </summary>
public static class ImageFormatCatalog
{
    public static IReadOnlyList<ImageFormatInfo> Available { get; } =
    [
        new(
            ImageFormat.Jpeg,
            "jpg",
            ".jpg",
            "JPEG",
            "mjpeg",
            "image2",
            SupportsQuality: true,
            SupportsLossless: false,
            SupportsChromaSubsampling: true,
            SupportsDpi: false,
            SupportsProgressive: false,
            PreservesExif: false,
            CanStripExif: true,
            Note: "内置 mjpeg 编码器只输出基线 JPEG，不写渐进式扫描，也不写 EXIF。"),
        new(
            ImageFormat.Png,
            "png",
            ".png",
            "PNG",
            "png",
            "image2",
            SupportsQuality: false,
            SupportsLossless: true,
            SupportsChromaSubsampling: false,
            SupportsDpi: true,
            SupportsProgressive: false,
            PreservesExif: true,
            CanStripExif: true,
            Note: "PNG 会保留源 EXIF；清除时在任务完成后删除 eXIf 与文本块。"),
        new(
            ImageFormat.WebP,
            "webp",
            ".webp",
            "WebP",
            "libwebp",
            "webp",
            SupportsQuality: true,
            SupportsLossless: true,
            SupportsChromaSubsampling: true,
            SupportsDpi: false,
            SupportsProgressive: false,
            PreservesExif: false,
            CanStripExif: true,
            Note: "libwebp 只接受 4:2:0 色度采样，且不写 EXIF。"),
        new(
            ImageFormat.Avif,
            "avif",
            ".avif",
            "AVIF",
            "libaom-av1",
            "avif",
            SupportsQuality: true,
            SupportsLossless: false,
            SupportsChromaSubsampling: true,
            SupportsDpi: false,
            SupportsProgressive: false,
            PreservesExif: false,
            CanStripExif: true,
            Note: "AVIF 通过 libaom-av1 单帧模式输出；无损需要 crf 0，本工具不提供；不写 EXIF。"),
        new(
            ImageFormat.Tiff,
            "tiff",
            ".tif",
            "TIFF",
            "tiff",
            "image2",
            SupportsQuality: false,
            SupportsLossless: true,
            SupportsChromaSubsampling: false,
            SupportsDpi: true,
            SupportsProgressive: false,
            PreservesExif: false,
            CanStripExif: true,
            Note: "使用 LZW 压缩，始终无损；ffmpeg 只重建必要标签，不复制源 EXIF/GPS。"),
        new(
            ImageFormat.Bmp,
            "bmp",
            ".bmp",
            "BMP",
            "bmp",
            "image2",
            SupportsQuality: false,
            SupportsLossless: true,
            SupportsChromaSubsampling: false,
            SupportsDpi: false,
            SupportsProgressive: false,
            PreservesExif: false,
            CanStripExif: true),
        new(
            ImageFormat.Gif,
            "gif",
            ".gif",
            "GIF",
            "gif",
            "gif",
            SupportsQuality: false,
            SupportsLossless: false,
            SupportsChromaSubsampling: false,
            SupportsDpi: false,
            SupportsProgressive: false,
            PreservesExif: false,
            CanStripExif: true,
            Note: "GIF 固定 256 色调色板；多帧请用动图模式；不写 EXIF。"),
        new(
            ImageFormat.Jxl,
            "jxl",
            ".jxl",
            "JPEG XL",
            "libjxl",
            "image2",
            SupportsQuality: true,
            SupportsLossless: true,
            SupportsChromaSubsampling: false,
            SupportsDpi: false,
            SupportsProgressive: false,
            PreservesExif: true,
            CanStripExif: false,
            Note: "质量映射到 libjxl 的 distance：0 为无损；会写入 EXIF，且无法移除。"),
    ];

    public static IReadOnlyList<ImageFormatRejection> Rejected { get; } =
    [
        new(
            "heic",
            "HEIC",
            "当前 ffmpeg 构建缺少 libheif，无法读写 HEIC。请先转换为 JPEG 或 PNG。"),
        new(
            "heif",
            "HEIF",
            "当前 ffmpeg 构建缺少 libheif，无法读写 HEIF/HEIC。请先转换为 JPEG 或 PNG。"),
        new(
            "ico",
            "ICO",
            "ICO 输出在该 ffmpeg 构建下损坏（只写 4 字节头），因此不提供。请改用 PNG。"),
    ];

    private static readonly Dictionary<string, ImageFormatInfo> ById = BuildIdLookup();

    public static ImageFormatInfo Get(ImageFormat format) =>
        Available.FirstOrDefault(info => info.Format == format)
        ?? throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown image format.");

    public static bool TryParse(string? value, out ImageFormatInfo info)
    {
        info = default!;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var key = Normalize(value);
        if (!ById.TryGetValue(key, out var found))
        {
            return false;
        }

        info = found;
        return true;
    }

    public static ImageFormatResolution Resolve(string? value)
    {
        if (TryParse(value, out var info))
        {
            return new ImageFormatResolution(info, null);
        }

        var key = Normalize(value);
        var rejected = Rejected.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.Ordinal));
        if (rejected is not null)
        {
            return new ImageFormatResolution(null, rejected.Reason);
        }

        return new ImageFormatResolution(
            null,
            string.IsNullOrWhiteSpace(value)
                ? "未选择输出格式。"
                : $"未知的输出格式“{value}”。可用：{string.Join("、", Available.Select(item => item.Id))}。");
    }

    public static ImageFormatResolution ResolveExtension(string? extensionOrPath)
    {
        if (string.IsNullOrWhiteSpace(extensionOrPath))
        {
            return new ImageFormatResolution(null, "文件没有扩展名。");
        }

        var extension = Path.GetExtension(extensionOrPath);
        if (string.IsNullOrEmpty(extension))
        {
            extension = extensionOrPath;
        }

        return Resolve(extension);
    }

    public static ImageFormatInfo? FromExtension(string? filePath)
    {
        var resolution = ResolveExtension(filePath);
        return resolution.Format;
    }

    /// <summary>
    /// Maps an ffprobe <c>format_name</c>/<c>codec_name</c> pair to a display label for the file list.
    /// </summary>
    public static string DescribeCodec(string? codecName, string? formatName)
    {
        var codec = codecName?.ToLowerInvariant();
        var mapped = codec switch
        {
            "mjpeg" or "jpegls" => "JPEG",
            "png" => "PNG",
            "webp" => "WebP",
            "av1" => "AV1",
            "tiff" => "TIFF",
            "bmp" => "BMP",
            "gif" => "GIF",
            "jpegxl" or "jxl" or "jpegxl_anim" => "JPEG XL",
            _ => null,
        };

        if (mapped is not null)
        {
            return mapped;
        }

        if (!string.IsNullOrWhiteSpace(formatName)
            && formatName.Contains("image2", StringComparison.OrdinalIgnoreCase))
        {
            return "图片序列";
        }

        return string.IsNullOrWhiteSpace(codecName) ? "未知" : codecName;
    }

    private static Dictionary<string, ImageFormatInfo> BuildIdLookup()
    {
        var lookup = new Dictionary<string, ImageFormatInfo>(StringComparer.Ordinal);
        foreach (var info in Available)
        {
            lookup[Normalize(info.Id)] = info;
            lookup[Normalize(info.Extension)] = info;
        }

        lookup["jpeg"] = lookup["jpg"];
        lookup["jpe"] = lookup["jpg"];
        lookup["tif"] = lookup["tiff"];
        return lookup;
    }

    private static string Normalize(string? value) =>
        (value ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
}
