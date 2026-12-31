using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Video;

/// <summary>Computes the single-pass x264 average bitrate for each input, reserving 4% for mux overhead.</summary>
public static class VideoSizeBudget
{
    public static int? CalculateKbps(VideoSettings settings, MediaInfo? source)
    {
        if (settings.TargetSizeMb is not { } size)
        {
            return null;
        }

        if (!double.IsFinite(size) || size is < 1 or > 100000)
        {
            throw new VideoConfigurationException("每个文件的目标大小应为 1 至 100000 MB。");
        }

        if (settings.Encoder != VideoEncoder.LibX264)
        {
            throw new VideoConfigurationException("按大小压缩使用 H.264（libx264），请重新选择按大小压缩预设。");
        }

        if (source?.Duration is not { TotalSeconds: > 0 } duration)
        {
            throw new VideoConfigurationException("无法获取有效时长，请使用按质量转码。");
        }

        if (!string.IsNullOrWhiteSpace(settings.Advanced.EncoderPrivateParameters)
            || !string.IsNullOrWhiteSpace(settings.Advanced.ExtraArguments)
            || settings.Advanced.MaxBitrateKbps is not null || settings.Advanced.BufferSizeKbps is not null)
        {
            throw new VideoConfigurationException("按大小压缩时请清空高级码率、缓冲区、编码器私有参数及额外 argv，避免覆盖计算结果。");
        }

        var hasAudio = source.Streams?.Any(stream => stream.Kind == MediaStreamKind.Audio) == true;
        var audioKbps = !hasAudio ? 0 : settings.Audio switch
        {
            VideoAudioMode.Remove => 0,
            VideoAudioMode.Aac128 => 128,
            VideoAudioMode.Aac192 or VideoAudioMode.Opus192 => 192,
            VideoAudioMode.Aac320 => 320,
            _ => throw new VideoConfigurationException("按大小压缩需要已知音频码率，请选择 AAC 或移除音轨。"),
        };

        var bitrate = Math.Floor(size * 8000 * 0.96 / duration.TotalSeconds) - audioKbps;
        if (bitrate < 64)
        {
            throw new VideoConfigurationException("目标大小不足，请增大目标值或降低音频码率。");
        }

        // A short clip given a large budget need not be padded to fill the target.
        return (int)Math.Min(200000, bitrate);
    }
}
