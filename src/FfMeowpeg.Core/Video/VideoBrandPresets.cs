namespace FfMeowpeg.Core.Video;

/// <summary>One brand preset: display metadata plus the settings it loads.</summary>
public sealed record VideoBrandPreset(
    VideoBrand Brand,
    string DisplayName,
    string Description,
    VideoSettings Settings);

public static class VideoBrandPresets
{
    public static VideoBrandPreset Custom { get; } = new(
        VideoBrand.Custom,
        "自定义",
        "不覆盖任何参数，编码器保持“自动（推荐）”，由本机硬件探测结果决定。",
        new VideoSettings { Encoder = VideoEncoder.Auto });

    public static VideoBrandPreset Sony { get; } = new(
        VideoBrand.Sony,
        "索尼 XAVC",
        "显式映射首条视频/音频流，跳过 XAVC MP4 里的 tmcd/data 流；HEVC 10bit 自动保留，S-Log/HLG 默认透传 HDR 标记。",
        new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            Speed = VideoSpeed.Quality,
            Quality = 23,
            Container = VideoContainer.Mp4,
            Denoise = VideoDenoise.Light,
            Hdr = VideoHdrMode.Auto,
            Audio = VideoAudioMode.Aac192,
            Brand = VideoBrand.Sony,
        });

    public static VideoBrandPreset Dji { get; } = new(
        VideoBrand.Dji,
        "大疆 DJI",
        "10bit D-Log 素材优先走 HEVC 10bit，轻降噪，MP4 + faststart。",
        new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            Speed = VideoSpeed.Balanced,
            Quality = 22,
            Container = VideoContainer.Mp4,
            Denoise = VideoDenoise.Light,
            Hdr = VideoHdrMode.Auto,
            Audio = VideoAudioMode.Aac192,
            Brand = VideoBrand.Dji,
        });

    public static VideoBrandPreset Canon { get; } = new(
        VideoBrand.Canon,
        "佳能 Canon",
        "H.264 8bit 保守压缩，保留原始帧率与色彩，适合交付剪辑软件。",
        new VideoSettings
        {
            Encoder = VideoEncoder.LibX264,
            Speed = VideoSpeed.Balanced,
            Quality = 20,
            Container = VideoContainer.Mp4,
            Denoise = VideoDenoise.Off,
            Hdr = VideoHdrMode.Auto,
            Audio = VideoAudioMode.Aac192,
            Brand = VideoBrand.Canon,
        });

    public static VideoBrandPreset GoPro { get; } = new(
        VideoBrand.GoPro,
        "GoPro",
        "运动相机高噪点素材，中等 hqdn3d 降噪 + HEVC，体积优先。",
        new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            Speed = VideoSpeed.Balanced,
            Quality = 24,
            Container = VideoContainer.Mp4,
            Denoise = VideoDenoise.Medium,
            Hdr = VideoHdrMode.Auto,
            Audio = VideoAudioMode.Aac192,
            Brand = VideoBrand.GoPro,
        });

    public static VideoBrandPreset IPhone { get; } = new(
        VideoBrand.IPhone,
        "iPhone",
        "iPhone HEVC 8bit 素材，快速编码、hvc1 标签保证 Apple 生态兼容。",
        new VideoSettings
        {
            Encoder = VideoEncoder.LibX265,
            Speed = VideoSpeed.Fast,
            Quality = 22,
            Container = VideoContainer.Mp4,
            Denoise = VideoDenoise.Off,
            Hdr = VideoHdrMode.Auto,
            Audio = VideoAudioMode.Aac192,
            Brand = VideoBrand.IPhone,
        });

    public static IReadOnlyList<VideoBrandPreset> All { get; } =
        [Custom, Sony, Dji, Canon, GoPro, IPhone];

    private static readonly Dictionary<VideoBrand, VideoBrandPreset> ByBrand =
        All.ToDictionary(preset => preset.Brand);

    public static VideoBrandPreset Get(VideoBrand brand) =>
        ByBrand.TryGetValue(brand, out var preset)
            ? preset
            : throw new ArgumentOutOfRangeException(nameof(brand), brand, "Unknown video brand preset.");
}
