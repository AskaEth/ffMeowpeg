namespace FfMeowpeg.Core.Video;

/// <summary>
/// What the trial-encode probe learned about one hardware encoder, projected out of the probe so the
/// selection policy stays a pure function with no dependency on ffmpeg or the process runner.
/// </summary>
/// <param name="IsAvailable">Whether the 8-bit trial encode succeeded.</param>
/// <param name="TenBitAvailable">Whether the 10-bit variant ran as well.</param>
public readonly record struct EncoderCapability(bool IsAvailable, bool TenBitAvailable);

/// <summary>Outcome of the automatic encoder policy: the concrete encoder plus a user-facing reason.</summary>
/// <param name="Encoder">A concrete encoder; never <see cref="VideoEncoder.Auto"/>.</param>
/// <param name="Reason">Why this encoder was picked, phrased for the parameter panel hint line.</param>
/// <param name="IsAutomatic">Whether the choice came from <see cref="VideoEncoder.Auto"/>.</param>
public sealed record VideoEncoderSelection(VideoEncoder Encoder, string Reason, bool IsAutomatic);

/// <summary>
/// Picks the best HEVC encoder for this machine, keeping the family the page has always defaulted to.
/// </summary>
/// <remarks>
/// <para>
/// Candidates are tried in the order NVENC, QSV, AMF, libx265. A hardware candidate is skipped when its
/// probe verdict says it cannot run, when it cannot deliver 10-bit output for a job that needs it, and
/// also when it has no verdict at all. A missing verdict means the trial encode has not finished yet (or
/// the probe layer itself failed), which is no evidence that the encoder works; treating it as available
/// would let the page queue a job for a GPU this machine may not have. Until real verdicts arrive, Auto
/// therefore stays on libx265 and switches to hardware once the probe reports it usable. The per-encoder
/// fail-open case (the probe could not even start) is already reported by
/// <c>HardwareEncoderProbe</c> as an explicit available verdict, so nothing is lost here.
/// </para>
/// <para>
/// This type is deliberately pure (no ffmpeg, no UI types) so the whole policy is table-testable.
/// </para>
/// </remarks>
public static class AutoEncoderSelector
{
    /// <summary>Label of the first encoder entry in the parameter panel.</summary>
    public const string AutoDisplayName = "自动（推荐）";

    /// <summary>The HEVC candidates in preference order; <see cref="VideoEncoder.LibX265"/> is the fallback.</summary>
    public static IReadOnlyList<VideoEncoder> HevcCandidates { get; } =
    [
        VideoEncoder.NvencHevc,
        VideoEncoder.QsvHevc,
        VideoEncoder.AmfHevc,
    ];

    /// <summary>
    /// Resolves the requested encoder into a concrete one. A manual choice always wins and is returned
    /// unchanged; only <see cref="VideoEncoder.Auto"/> consults the probe verdicts.
    /// </summary>
    /// <param name="requested">The encoder the panel currently shows, possibly <see cref="VideoEncoder.Auto"/>.</param>
    /// <param name="capabilities">
    /// Probe verdicts by encoder; a hardware encoder without a verdict is treated as still probing and
    /// skipped. Entries for CPU encoders are not expected.
    /// </param>
    /// <param name="requiresTenBit">Whether the job must output 10 bits, e.g. explicit 10-bit or a 10-bit source.</param>
    public static VideoEncoderSelection Select(
        VideoEncoder requested,
        IReadOnlyDictionary<VideoEncoder, EncoderCapability> capabilities,
        bool requiresTenBit)
    {
        ArgumentNullException.ThrowIfNull(capabilities);

        if (requested != VideoEncoder.Auto)
        {
            return new VideoEncoderSelection(
                requested,
                $"手动选择：{VideoEncoders.Get(requested).DisplayName}",
                IsAutomatic: false);
        }

        var skipped = new List<string>(HevcCandidates.Count);
        foreach (var candidate in HevcCandidates)
        {
            if (SkipReason(candidate, capabilities, requiresTenBit) is { } skip)
            {
                skipped.Add(skip);
                continue;
            }

            var picked = AvailableReason(candidate, requiresTenBit);
            var reason = skipped.Count > 0 ? string.Join("；", skipped) + "；" + picked : picked;
            return new VideoEncoderSelection(candidate, reason, IsAutomatic: true);
        }

        // libx265 is always usable, so it is the last resort and never fails late inside ffmpeg.
        var fallbackReason = skipped.Count > 0
            ? string.Join("；", skipped)
            : "没有可用的硬件编码器";
        return new VideoEncoderSelection(VideoEncoder.LibX265, fallbackReason, IsAutomatic: true);
    }

    /// <summary>
    /// Applies <see cref="Select"/> to settings, so a job or command preview can never observe
    /// <see cref="VideoEncoder.Auto"/>. Settings that already name a concrete encoder are returned as-is,
    /// which keeps old (libx265) settings working exactly as before.
    /// </summary>
    /// <param name="settings">The panel settings, possibly still carrying <see cref="VideoEncoder.Auto"/>.</param>
    /// <param name="capabilities">Probe verdicts by encoder; see <see cref="Select"/>.</param>
    /// <param name="sourceNeedsTenBit">
    /// Whether any source in the batch is 10-bit; explicit 10-bit and tone-mapping are derived from
    /// <paramref name="settings"/> itself via
    /// <see cref="RequiresTenBit(VideoBitDepthMode, VideoHdrMode, bool)"/>.
    /// </param>
    public static VideoSettings ResolveSettings(
        VideoSettings settings,
        IReadOnlyDictionary<VideoEncoder, EncoderCapability> capabilities,
        bool sourceNeedsTenBit = false)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (settings.Encoder != VideoEncoder.Auto)
        {
            return settings;
        }

        var requiresTenBit = RequiresTenBit(settings.BitDepth, settings.Hdr, sourceNeedsTenBit);
        return settings with
        {
            Encoder = Select(VideoEncoder.Auto, capabilities, requiresTenBit).Encoder,
        };
    }

    /// <summary>
    /// Whether the job must produce 10-bit output, mirroring <see cref="VideoJobBuilder.ResolveTenBit"/>:
    /// explicit 10-bit demands it, Auto depth inherits it from a 10-bit source, and tone-mapping never
    /// does. Forcing HDR on an 8-bit source still outputs 8 bits, so the HDR mode alone does not require
    /// 10-bit hardware.
    /// </summary>
    /// <param name="bitDepth">The panel's bit-depth mode.</param>
    /// <param name="hdr">The panel's HDR mode.</param>
    /// <param name="sourceNeedsTenBit">
    /// Whether any source in the batch carries 10-bit video; only consulted for
    /// <see cref="VideoBitDepthMode.Auto"/>, because explicit 8-bit output overrides the source depth.
    /// </param>
    public static bool RequiresTenBit(
        VideoBitDepthMode bitDepth,
        VideoHdrMode hdr,
        bool sourceNeedsTenBit = false) =>
        hdr != VideoHdrMode.TonemapToSdr
        && (bitDepth == VideoBitDepthMode.Ten
            || (bitDepth == VideoBitDepthMode.Auto && sourceNeedsTenBit));

    private static string? SkipReason(
        VideoEncoder encoder,
        IReadOnlyDictionary<VideoEncoder, EncoderCapability> capabilities,
        bool requiresTenBit)
    {
        // A missing verdict means the trial encode has not finished (or the probe layer failed). That is
        // no evidence the encoder works, so the candidate moves down and Auto stays on libx265 until the
        // probe reports a real verdict. Probe-layer fail-open is already an explicit available verdict.
        if (!capabilities.TryGetValue(encoder, out var capability))
        {
            return $"{ShortName(encoder)} 探测未完成";
        }

        if (!capability.IsAvailable)
        {
            return $"{ShortName(encoder)} 不可用";
        }

        return requiresTenBit && !capability.TenBitAvailable
            ? $"{ShortName(encoder)} 不支持 10bit"
            : null;
    }

    private static string AvailableReason(VideoEncoder encoder, bool requiresTenBit) =>
        requiresTenBit ? $"{ShortName(encoder)} 可用且支持 10bit" : $"{ShortName(encoder)} 可用";

    private static string ShortName(VideoEncoder encoder) => encoder switch
    {
        VideoEncoder.NvencHevc => "NVENC",
        VideoEncoder.QsvHevc => "QSV",
        VideoEncoder.AmfHevc => "AMF",
        _ => VideoEncoders.Get(encoder).FfmpegName,
    };
}
