namespace FfMeowpeg.Core.Video;

/// <summary>Container facts and the compatibility rules that make a bad combination fail loudly.</summary>
public static class VideoContainers
{
    public static IReadOnlyList<VideoContainer> All { get; } =
    [
        VideoContainer.Mp4,
        VideoContainer.Mkv,
        VideoContainer.Mov,
        VideoContainer.Webm,
        VideoContainer.Ts,
    ];

    public static string Extension(VideoContainer container) => container switch
    {
        VideoContainer.Mp4 => ".mp4",
        VideoContainer.Mkv => ".mkv",
        VideoContainer.Mov => ".mov",
        VideoContainer.Webm => ".webm",
        VideoContainer.Ts => ".ts",
        _ => throw new ArgumentOutOfRangeException(nameof(container), container, "Unknown video container."),
    };

    public static string DisplayName(VideoContainer container) => container switch
    {
        VideoContainer.Mp4 => "MP4 (.mp4)",
        VideoContainer.Mkv => "Matroska (.mkv)",
        VideoContainer.Mov => "QuickTime (.mov)",
        VideoContainer.Webm => "WebM (.webm)",
        VideoContainer.Ts => "MPEG-TS (.ts)",
        _ => throw new ArgumentOutOfRangeException(nameof(container), container, "Unknown video container."),
    };

    public static bool SupportsFastStart(VideoContainer container) =>
        container is VideoContainer.Mp4 or VideoContainer.Mov;

    public static bool SupportsVideo(VideoContainer container, VideoEncoder encoder) => container switch
    {
        VideoContainer.Mkv => true,
        VideoContainer.Mp4 => encoder is VideoEncoder.LibX265
            or VideoEncoder.LibX264
            or VideoEncoder.NvencHevc
            or VideoEncoder.NvencH264
            or VideoEncoder.NvencAv1
            or VideoEncoder.AmfHevc
            or VideoEncoder.AmfH264
            or VideoEncoder.AmfAv1
            or VideoEncoder.QsvHevc
            or VideoEncoder.QsvH264
            or VideoEncoder.QsvAv1
            or VideoEncoder.SvtAv1,
        VideoContainer.Mov => encoder is VideoEncoder.LibX265
            or VideoEncoder.LibX264
            or VideoEncoder.NvencHevc
            or VideoEncoder.NvencH264
            or VideoEncoder.AmfHevc
            or VideoEncoder.AmfH264
            or VideoEncoder.QsvHevc
            or VideoEncoder.QsvH264
            or VideoEncoder.ProRes
            or VideoEncoder.DnxHr,
        VideoContainer.Webm => encoder is VideoEncoder.Vp9
            or VideoEncoder.SvtAv1
            or VideoEncoder.NvencAv1
            or VideoEncoder.AmfAv1
            or VideoEncoder.QsvAv1,
        VideoContainer.Ts => encoder is VideoEncoder.LibX265
            or VideoEncoder.LibX264
            or VideoEncoder.NvencHevc
            or VideoEncoder.NvencH264
            or VideoEncoder.AmfHevc
            or VideoEncoder.AmfH264
            or VideoEncoder.QsvHevc
            or VideoEncoder.QsvH264,
        _ => false,
    };

    /// <summary>
    /// Audio rule for one container, given the probed codec of the first audio stream. Returns a diagnostic
    /// message, or <c>null</c> when the combination is valid.
    /// </summary>
    /// <remarks>
    /// WebM only carries Vorbis/Opus, so copying an AAC source would fail with ffmpeg's generic WebM error.
    /// <paramref name="sourceProbed"/> separates "no audio stream at all" (copy is a harmless no-op) from
    /// "the probe has not finished" (the codec is unknown, so copying cannot be promised).
    /// </remarks>
    public static string? DescribeAudioProblem(
        VideoContainer container,
        VideoAudioMode audio,
        string? sourceAudioCodec,
        bool sourceProbed = false)
    {
        if (container == VideoContainer.Webm)
        {
            return audio switch
            {
                VideoAudioMode.Remove or VideoAudioMode.Opus192 => null,
                VideoAudioMode.Copy => !sourceProbed
                    ? "无法确认源音频编码：WebM 只接受 Opus/Vorbis 复制；请选择“Opus 192k”（转码）或“移除音轨”，或改用 MKV。"
                    : sourceAudioCodec is null || IsOpusOrVorbis(sourceAudioCodec)
                        ? null
                        : $"源音频编码为 {sourceAudioCodec}，WebM 无法直接复制；请选择“Opus 192k”（转码）或“移除音轨”，或改用 MKV。",
                _ => "WebM 不支持 AAC 音频：请选择“Opus 192k”或“移除音轨”，或改用 MKV。",
            };
        }

        if (audio == VideoAudioMode.Opus192)
        {
            return container == VideoContainer.Mkv
                ? null
                : "Opus 音频只用于 WebM/MKV 容器；请选择 AAC、复制原始音轨，或改用 MKV。";
        }

        return null;
    }

    public static bool IsOpusOrVorbis(string? codec) =>
        !string.IsNullOrWhiteSpace(codec)
        && (codec.Equals("opus", StringComparison.OrdinalIgnoreCase)
            || codec.Equals("vorbis", StringComparison.OrdinalIgnoreCase));

    public static string EncoderSuggestion(VideoContainer container) => container switch
    {
        VideoContainer.Mp4 => "请改用 Matroska (.mkv)，或选择 H.264/HEVC/AV1 编码器。",
        VideoContainer.Mov => "请改用 Matroska (.mkv)，或选择 ProRes / DNxHR / H.264 / HEVC。",
        VideoContainer.Webm => "WebM 只支持 VP9 与 AV1，请选择对应编码器或改用 MKV。",
        VideoContainer.Ts => "请改用 Matroska (.mkv) 或 MP4，或选择 H.264 / HEVC 编码器。",
        _ => "请改用 Matroska (.mkv)。",
    };
}
