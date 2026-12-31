using System.Globalization;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Execution;

namespace FfMeowpeg.Core.Video;

/// <summary>
/// Turns <see cref="VideoSettings"/> into a complete ffmpeg argv list.
/// </summary>
/// <remarks>
/// <para>
/// Every command maps the first video stream and the optional first audio stream explicitly
/// (<c>-map 0:V:0 -map 0:a:0?</c>) instead of using <c>-map 0</c>: camera files such as Sony XAVC MP4s
/// carry <c>tmcd</c>/<c>data</c> streams that <c>-map 0</c> tries to mux and ffmpeg rejects. The
/// <c>?</c> keeps files without audio working.
/// </para>
/// <para>
/// Progress always uses <see cref="FfmpegArgumentsBuilder.WithProgress"/> so the queue can parse
/// <c>out_time_us</c> from stdout.
/// </para>
/// </remarks>
public static class VideoJobBuilder
{
    private const string TonemapTail =
        "t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,"
        + "zscale=t=bt709:m=bt709:r=tv,format=yuv420p";

    /// <summary>
    /// Tone-mapping for untagged or partially tagged sources, where zscale has nothing to work with.
    /// libplacebo reads the frame metadata and tolerates unknown input tags.
    /// </summary>
    private const string LibplaceboTonemapFilter =
        "libplacebo=tonemapping=hable:colorspace=bt709:color_primaries=bt709:color_trc=bt709:"
        + "range=tv:format=yuv420p";

    private const string DeinterlaceFilter = "bwdif=mode=send_frame:parity=auto:deint=all";

    /// <summary>Quality target used by the hardware trial encode; any in-range value proves the encoder.</summary>
    private const int ProbeQuality = 24;

    /// <summary>
    /// Trial-encode source size. Some hardware encoders reject small frames outright: on the survey machine
    /// a 64×64 frame makes hevc_amf and h264_amf fail in <c>encoder-&gt;Init()</c> with error 5
    /// (exit -558323010), while 128×128 and 320×240 encode fine. The probe therefore keeps one frame but at
    /// a resolution every hardware encoder accepts.
    /// </summary>
    private const string ProbeSource = "color=c=black:s=320x240:d=0.04";

    private static readonly string[] TenBitPixelFormatMarkers =
    [
        "10le", "10be", "12le", "12be", "16le", "16be", "p010", "p210", "p410",
    ];

    public static IReadOnlyList<string> Build(
        string inputPath,
        string outputPath,
        VideoSettings settings,
        MediaInfo? source = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(settings);

        var definition = VideoEncoders.Get(settings.Encoder);
        Validate(settings, definition, source);

        var targetKbps = VideoSizeBudget.CalculateKbps(settings, source);
        var tenBit = ResolveTenBit(settings, source);
        var preserveHdr = ResolveHdrPreserve(settings, source);
        var filter = BuildFilterChain(settings, source);
        var extraArguments = VideoExtraArguments.Parse(
            settings.Advanced.ExtraArguments,
            inputPath,
            outputPath);

        var builder = FfmpegArgumentsBuilder.Create()
            .HideBanner()
            .NoStdin()
            .OverwriteOutput()
            .LogLevel("error")
            .WithProgress();

        builder.AddInput(inputPath);
        builder.AddOutput(outputPath, output =>
        {
            // Uppercase V excludes album art and thumbnails, matching the stream used for HDR/depth.
            output.Map("0:V:0");
            if (settings.Audio != VideoAudioMode.Remove)
            {
                output.Map("0:a:0?");
            }

            ConfigureVideo(output, settings, definition, tenBit, preserveHdr, filter, targetKbps);
            ConfigureAudio(output, settings);
            ConfigureContainer(output, settings, definition);
        });

        var arguments = builder.Build().ToList();
        if (extraArguments.Count > 0)
        {
            // Extra argv is the last output-option group: the output path is always the final token, so
            // inserting before it keeps every user argument inside this output's scope.
            arguments.InsertRange(arguments.Count - 1, extraArguments);
        }

        return arguments;
    }

    /// <summary>Builds the queue definition with the same argv as <see cref="Build"/>.</summary>
    public static JobDefinition BuildDefinition(
        string inputPath,
        string outputPath,
        VideoSettings settings,
        MediaInfo? source = null,
        int priority = 0)
    {
        var arguments = Build(inputPath, outputPath, settings, source);
        return new JobDefinition(
            MediaKind.Video,
            inputPath,
            outputPath,
            arguments,
            VideoBrandPresets.Get(settings.Brand).DisplayName,
            priority);
    }

    /// <summary>
    /// One-frame trial encode used to prove that a hardware encoder really runs on this machine.
    /// </summary>
    /// <remarks>
    /// The argv reuses the production encoder options (<c>-rc cqp</c> for AMF, <c>-global_quality</c> for
    /// QSV) so the probe also validates the recipe, then writes to the null muxer: nothing touches disk and
    /// the run takes about a second, dominated by encoder initialisation.
    /// </remarks>
    /// <exception cref="ArgumentException">The encoder is not hardware, or 10-bit is not supported.</exception>
    public static IReadOnlyList<string> BuildProbeArguments(VideoEncoder encoder, bool tenBit)
    {
        var definition = VideoEncoders.Get(encoder);
        if (!definition.IsHardware)
        {
            throw new ArgumentException($"{definition.DisplayName} 不是硬件编码器，无需试编码。", nameof(encoder));
        }

        if (tenBit && !definition.SupportsTenBit)
        {
            throw new ArgumentException($"{definition.DisplayName} 不支持 10bit 输出。", nameof(encoder));
        }

        var settings = new VideoSettings
        {
            Encoder = encoder,
            BitDepth = tenBit ? VideoBitDepthMode.Ten : VideoBitDepthMode.Eight,
            Quality = Math.Min(ProbeQuality, definition.MaxQuality),
        };

        var builder = FfmpegArgumentsBuilder.Create()
            .HideBanner()
            .NoStdin()
            .OverwriteOutput()
            .LogLevel("error");

        builder.AddInput(ProbeSource, input => input.Format("lavfi"));
        builder.AddOutput("-", output =>
        {
            output.Option("-frames:v", "1");
            ConfigureEncoderOptions(output, settings, definition, tenBit);
            output.PixelFormat(VideoEncoders.ResolvePixelFormat(definition, tenBit));

            if (definition.Family == VideoCodecFamily.Hevc && tenBit)
            {
                output.Profile("main10");
            }

            output.Format("null");
        });

        return builder.Build();
    }

    /// <summary>
    /// Resolves the output bit depth. An explicit 10-bit request only reaches this method after
    /// validation; <see cref="VideoBitDepthMode.Auto"/> copies the source depth when the encoder can
    /// carry it, and tone-mapping always ends in 8-bit BT.709.
    /// </summary>
    /// <remarks>
    /// Auto without a probe result is rejected instead of assumed 8-bit: the page promises 10-bit output
    /// for camera material, and a silent downgrade is worse than a retry once the probe finishes.
    /// </remarks>
    public static bool ResolveTenBit(VideoSettings settings, MediaInfo? source)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (settings.Hdr == VideoHdrMode.TonemapToSdr)
        {
            return false;
        }

        if (settings.BitDepth != VideoBitDepthMode.Auto)
        {
            return settings.BitDepth == VideoBitDepthMode.Ten;
        }

        if (source is null)
        {
            throw new VideoConfigurationException(
                "位深为“自动”时需要媒体探测结果：请等待探测完成，或显式选择 8bit / 10bit。");
        }

        var definition = VideoEncoders.Get(settings.Encoder);
        if (!definition.SupportsTenBit)
        {
            return false;
        }

        if (FirstVideoStream(source) is null)
        {
            throw new VideoConfigurationException("探测结果中没有视频流，无法确定输出位深。");
        }

        return SourceIsTenBit(source);
    }

    /// <summary>
    /// Whether the probed source carries 10-bit video, i.e. Auto bit depth would keep ten bits.
    /// </summary>
    /// <remarks>
    /// The automatic encoder policy uses this to avoid picking a hardware encoder that can only do 8-bit
    /// when the batch contains 10-bit material. A missing video stream is not ten-bit rather than an error,
    /// because this is a selection hint and the normal validation reports broken probes later.
    /// </remarks>
    public static bool SourceIsTenBit(MediaInfo? source)
    {
        var video = FirstVideoStream(source);
        return video is not null
            && (video.BitDepth >= 10 || IsTenBitPixelFormat(video.PixelFormat));
    }

    /// <summary>
    /// Whether HDR signalling should be written. <see cref="VideoHdrMode.Auto"/> only keeps it when the
    /// probe reports a PQ/HLG transfer or a BT.2020 colour description; tone-mapping never preserves.
    /// </summary>
    public static bool ResolveHdrPreserve(VideoSettings settings, MediaInfo? source)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (settings.Hdr != VideoHdrMode.Auto)
        {
            return settings.Hdr == VideoHdrMode.Preserve;
        }

        if (source is null)
        {
            throw new VideoConfigurationException(
                "HDR 为“自动识别”时需要媒体探测结果：请等待探测完成，或显式选择“强制保留 HDR”/“HDR→SDR”。");
        }

        var video = FirstVideoStream(source);
        if (video?.Color is not { } color)
        {
            return false;
        }

        return IsHdrTransfer(color.Transfer)
            || IsBt2020(color.Primaries)
            || IsBt2020(color.Space);
    }

    /// <summary>Comma-joined filter graph, or <c>null</c> when no filter applies.</summary>
    public static string? BuildFilterChain(VideoSettings settings, MediaInfo? source = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var filters = new List<string>();

        if (settings.Hdr == VideoHdrMode.TonemapToSdr)
        {
            filters.Add(BuildTonemapFilter(source));
        }

        if (settings.Deinterlace)
        {
            filters.Add(DeinterlaceFilter);
        }

        if (DenoiseFilter(settings.Denoise) is { } denoise)
        {
            filters.Add(denoise);
        }

        if (settings.Crop is { } crop)
        {
            filters.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"crop={crop.Width}:{crop.Height}:{crop.X}:{crop.Y}"));
        }

        if (settings.MaxLongEdge is { } edge)
        {
            filters.Add(string.Create(CultureInfo.InvariantCulture,
                $"scale='min(iw,{edge})':'min(ih,{edge})':force_original_aspect_ratio=decrease:force_divisible_by=2:flags=lanczos"));
        }
        else if (settings.Width is { } width && settings.Height is { } height)
        {
            filters.Add(string.Create(CultureInfo.InvariantCulture, $"scale={width}:{height}:flags=lanczos"));
        }
        else if (settings.Width is { } onlyWidth)
        {
            filters.Add(string.Create(CultureInfo.InvariantCulture, $"scale={onlyWidth}:-2:flags=lanczos"));
        }
        else if (settings.Height is { } onlyHeight)
        {
            filters.Add(string.Create(CultureInfo.InvariantCulture, $"scale=-2:{onlyHeight}:flags=lanczos"));
        }

        if (RotationFilter(settings.Rotation) is { } rotation)
        {
            filters.Add(rotation);
        }

        if (settings.FrameRate is { } frameRate)
        {
            filters.Add(string.Create(CultureInfo.InvariantCulture, $"fps={frameRate:0.###}"));
        }

        if (SharpenFilter(settings.Sharpen) is { } sharpen)
        {
            filters.Add(sharpen);
        }

        if (NormalizeFilter(settings.Advanced.ExtraVideoFilters) is { } extraFilters)
        {
            filters.Add(extraFilters);
        }

        return filters.Count == 0 ? null : string.Join(",", filters);
    }

    private static void ConfigureVideo(
        FfmpegOutputOptions output,
        VideoSettings settings,
        VideoEncoderDefinition definition,
        bool tenBit,
        bool preserveHdr,
        string? filter,
        int? targetKbps)
    {
        ConfigureEncoderOptions(output, settings, definition, tenBit, targetKbps);

        output.PixelFormat(VideoEncoders.ResolvePixelFormat(definition, tenBit));

        if (definition.Family == VideoCodecFamily.Hevc && tenBit)
        {
            // -profile:v main10 is only valid for the HEVC family; libx264 rejects it outright.
            output.Profile("main10");
        }
        else if (settings.Encoder == VideoEncoder.Vp9)
        {
            output.Profile(tenBit ? "2" : "0");
        }

        ConfigureHdr(output, settings, preserveHdr);
        ConfigureAdvancedOverrides(output, settings, definition);

        if (filter is not null)
        {
            output.VideoFilter(filter);
        }
    }

    /// <summary>Codec, rate control and rate-specific private options for one encoder.</summary>
    private static void ConfigureEncoderOptions(
        FfmpegOutputOptions output,
        VideoSettings settings,
        VideoEncoderDefinition definition,
        bool tenBit,
        int? targetKbps = null)
    {
        output.VideoCodec(definition.FfmpegName);

        var quality = settings.Quality.ToString(CultureInfo.InvariantCulture);

        switch (settings.Encoder)
        {
            case VideoEncoder.LibX265:
                output.Preset(X265Preset(settings.Speed));
                output.Crf(settings.Quality);
                break;
            case VideoEncoder.LibX264:
                output.Preset(X264Preset(settings.Speed));
                if (targetKbps is { } bitrate)
                {
                    output.VideoBitrate(bitrate.ToString(CultureInfo.InvariantCulture) + "k");
                }
                else
                {
                    output.Crf(settings.Quality);
                }
                break;
            case VideoEncoder.NvencHevc:
            case VideoEncoder.NvencH264:
            case VideoEncoder.NvencAv1:
                output.Preset(NvencPreset(settings.Speed));
                output.Option("-rc", "vbr");
                output.VideoBitrate("0");
                output.Cq(settings.Quality);
                output.Option("-multipass", "fullres");
                output.Option("-tune", "hq");
                output.Option("-spatial-aq", "1");
                break;
            case VideoEncoder.AmfHevc:
            case VideoEncoder.AmfH264:
            case VideoEncoder.AmfAv1:
                // AMF has no constant-quality mode: CQP is the only knob that means "same target at any
                // bitrate". -usage transcoding is the generic transcode profile (not low-latency/webcam).
                output.Option("-usage", "transcoding");
                output.Option("-quality", AmfQuality(settings.Speed));
                output.Option("-rc", "cqp");
                output.Option("-qp_i", quality);
                output.Option("-qp_p", quality);
                break;
            case VideoEncoder.QsvHevc:
            case VideoEncoder.QsvH264:
            case VideoEncoder.QsvAv1:
                // ICQ mode: -global_quality is the QSV constant-quality target, no -b:v involved.
                output.Preset(QsvPreset(settings.Speed));
                output.Option("-global_quality", quality);
                break;
            case VideoEncoder.SvtAv1:
                output.Preset(SvtAv1Preset(settings.Speed));
                output.Crf(settings.Quality);
                break;
            case VideoEncoder.Vp9:
                output.Crf(settings.Quality);
                output.VideoBitrate("0");
                output.Option("-row-mt", "1");
                output.Option("-cpu-used", Vp9CpuUsed(settings.Speed));
                break;
            case VideoEncoder.ProRes:
                output.Profile("3");
                output.Option("-vendor", "apl0");
                break;
            case VideoEncoder.DnxHr:
                output.Profile(tenBit ? "dnxhr_hqx" : "dnxhr_hq");
                break;
            case VideoEncoder.Ffv1:
                output.Option("-level", "3");
                break;
            default:
                throw new VideoConfigurationException($"未实现的编码器：{definition.DisplayName}。");
        }
    }

    private static void ConfigureHdr(
        FfmpegOutputOptions output,
        VideoSettings settings,
        bool preserve)
    {
        switch (settings.Encoder)
        {
            case VideoEncoder.LibX265:
                // x265 always runs with its log level turned down; HDR colour signalling rides along
                // because -color_primaries / -color_trc do not survive to the encoded bitstream. User
                // private parameters are merged here so a second -x265-params can never overwrite them.
                output.Option("-x265-params", X265Parameters(settings.Advanced, preserve));
                return;
            case VideoEncoder.LibX264:
                if (X264Parameters(settings.Advanced, preserve) is { Length: > 0 } x264Parameters)
                {
                    output.Option("-x264-params", x264Parameters);
                }

                return;
            default:
                break;
        }

        if (!preserve)
        {
            return;
        }

        output.Option("-colorspace", "bt2020nc");
        output.Option("-color_primaries", "bt2020");
        output.Option("-color_trc", "smpte2084");
    }

    /// <summary>
    /// Advanced structured overrides, emitted after the generated options so ffmpeg's last-wins rule makes
    /// them replace the page presets. Their order is part of the written contract and is fixed by tests.
    /// </summary>
    private static void ConfigureAdvancedOverrides(
        FfmpegOutputOptions output,
        VideoSettings settings,
        VideoEncoderDefinition definition)
    {
        var advanced = settings.Advanced;

        if (advanced.GopFrames is { } gop)
        {
            output.Option("-g", gop.ToString(CultureInfo.InvariantCulture));
        }

        if (advanced.BFrames is { } bFrames)
        {
            output.Option("-bf", bFrames.ToString(CultureInfo.InvariantCulture));
        }

        if (advanced.ReferenceFrames is { } referenceFrames)
        {
            output.Option("-refs", referenceFrames.ToString(CultureInfo.InvariantCulture));
        }

        if (advanced.LookaheadFrames is { } lookahead && settings.Encoder != VideoEncoder.LibX265)
        {
            ApplyLookahead(output, settings.Encoder, lookahead);
        }

        if (advanced.MaxBitrateKbps is { } maxBitrate)
        {
            output.Option("-maxrate", maxBitrate.ToString(CultureInfo.InvariantCulture) + "k");
        }

        if (advanced.BufferSizeKbps is { } bufferSize)
        {
            output.Option("-bufsize", bufferSize.ToString(CultureInfo.InvariantCulture) + "k");
        }

        if (NormalizeText(advanced.Profile) is { } profile)
        {
            output.Profile(profile);
        }

        if (NormalizeText(advanced.Level) is { } level)
        {
            output.Option("-level", level);
        }

        if (NormalizeText(advanced.PixelFormat) is { } pixelFormat)
        {
            output.PixelFormat(pixelFormat);
        }

        ConfigurePrivateOptions(output, settings, definition);
    }

    private static void ApplyLookahead(
        FfmpegOutputOptions output,
        VideoEncoder encoder,
        int frames)
    {
        var value = frames.ToString(CultureInfo.InvariantCulture);
        switch (encoder)
        {
            case VideoEncoder.LibX264:
            case VideoEncoder.NvencHevc:
            case VideoEncoder.NvencH264:
            case VideoEncoder.NvencAv1:
                output.Option("-rc-lookahead", value);
                break;
            case VideoEncoder.AmfHevc:
            case VideoEncoder.AmfH264:
            case VideoEncoder.AmfAv1:
                output.Option("-pa_lookahead_buffer_depth", value);
                break;
            case VideoEncoder.QsvHevc:
            case VideoEncoder.QsvH264:
            case VideoEncoder.QsvAv1:
                // QSV only enters the lookahead rate-control mode when -look_ahead is set.
                output.Option("-look_ahead", "1");
                output.Option("-look_ahead_depth", value);
                break;
            case VideoEncoder.SvtAv1:
                output.Option("-la_depth", value);
                break;
            case VideoEncoder.Vp9:
                output.Option("-lag-in-frames", value);
                break;
            default:
                throw new VideoConfigurationException(
                    $"{VideoEncoders.Get(encoder).DisplayName} 不支持 lookahead；请留空或改用其他编码器。");
        }
    }

    /// <summary>
    /// Maps the private-parameter text onto the encoder's real option shape. x265 and x264 already merged
    /// theirs in <see cref="ConfigureHdr"/>; SVT-AV1 uses its <c>-svtav1-params</c> list and hardware
    /// encoders take each pair as a separate <c>-key value</c> option.
    /// </summary>
    private static void ConfigurePrivateOptions(
        FfmpegOutputOptions output,
        VideoSettings settings,
        VideoEncoderDefinition definition)
    {
        if (settings.Encoder is VideoEncoder.LibX265 or VideoEncoder.LibX264)
        {
            // Already merged into -x265-params / -x264-params by ConfigureHdr.
            return;
        }

        if (string.IsNullOrWhiteSpace(settings.Advanced.EncoderPrivateParameters))
        {
            return;
        }

        var pairs = settings.Advanced.EncoderPrivateParameters;

        switch (settings.Encoder)
        {
            case VideoEncoder.SvtAv1:
                output.Option(
                    "-svtav1-params",
                    FormatParameters(ParsePrivateParameters(pairs, definition.DisplayName)));
                return;
            case VideoEncoder.NvencHevc:
            case VideoEncoder.NvencH264:
            case VideoEncoder.NvencAv1:
            case VideoEncoder.AmfHevc:
            case VideoEncoder.AmfH264:
            case VideoEncoder.AmfAv1:
            case VideoEncoder.QsvHevc:
            case VideoEncoder.QsvH264:
            case VideoEncoder.QsvAv1:
                foreach (var pair in ParseHardwarePrivateParameters(pairs, definition.DisplayName))
                {
                    var option = "-" + pair.Key;
                    if (VideoExtraArguments.IsForbiddenOption(option))
                    {
                        throw new VideoConfigurationException(
                            $"编码器私有参数不能生成 {option}：该选项由任务模型独占管理。");
                    }

                    output.Option(option, pair.Value);
                }

                return;
            default:
                throw new VideoConfigurationException(
                    $"{definition.DisplayName} 不支持编码器私有参数；请改用额外 argv。");
        }
    }

    private static string X265Parameters(VideoAdvancedSettings advanced, bool preserve)
    {
        var parameters = ParseUserParameters(advanced.EncoderPrivateParameters, "libx265");

        if (advanced.LookaheadFrames is { } lookahead)
        {
            SetParameter(parameters, "rc-lookahead", lookahead.ToString(CultureInfo.InvariantCulture));
        }

        if (preserve)
        {
            SetParameter(parameters, "colorprim", "bt2020");
            SetParameter(parameters, "transfer", "smpte2084");
            SetParameter(parameters, "colormatrix", "bt2020nc");
        }

        // The queue reads progress from stderr-free stdout; keep x265 quiet even when the user supplies
        // their own log-level. HDR keys are re-added last for the same reason.
        SetParameter(parameters, "log-level", "error");
        return FormatParameters(parameters);
    }

    private static string X264Parameters(VideoAdvancedSettings advanced, bool preserve)
    {
        var parameters = ParseUserParameters(advanced.EncoderPrivateParameters, "libx264");

        if (preserve)
        {
            SetParameter(parameters, "colorprim", "bt2020");
            SetParameter(parameters, "transfer", "smpte2084");
            SetParameter(parameters, "colormatrix", "bt2020nc");
        }

        return FormatParameters(parameters);
    }

    private static List<KeyValuePair<string, string>> ParseUserParameters(string? text, string encoderName) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : ParsePrivateParameters(text, encoderName);

    private static void SetParameter(
        List<KeyValuePair<string, string>> parameters,
        string key,
        string value)
    {
        parameters.RemoveAll(pair => pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        parameters.Add(new KeyValuePair<string, string>(key, value));
    }

    private static string FormatParameters(IReadOnlyList<KeyValuePair<string, string>> parameters) =>
        string.Join(":", parameters.Select(pair => pair.Key + "=" + pair.Value));

    private static List<KeyValuePair<string, string>> ParsePrivateParameters(string text, string encoderName)
    {
        var pairs = new List<KeyValuePair<string, string>>();

        foreach (var rawSegment in text.Split(':'))
        {
            var segment = rawSegment.Trim();
            if (segment.Length == 0)
            {
                continue;
            }

            var equals = segment.IndexOf('=');
            if (equals < 0)
            {
                throw new VideoConfigurationException(
                    $"{encoderName} 的编码器私有参数必须以 key=value 形式并用 : 分隔（“{segment}”缺少 =）。");
            }

            AddPrivateParameter(pairs, segment, equals, encoderName);
        }

        if (pairs.Count == 0)
        {
            throw new VideoConfigurationException(
                $"{encoderName} 的编码器私有参数至少需要一个 key=value 项。");
        }

        return pairs;
    }

    /// <summary>
    /// Hardware encoders receive each pair as its own option, so a value may contain a colon. A segment
    /// without "=" therefore continues the previous value instead of starting a new pair.
    /// </summary>
    private static List<KeyValuePair<string, string>> ParseHardwarePrivateParameters(
        string text,
        string encoderName)
    {
        var pairs = new List<KeyValuePair<string, string>>();

        foreach (var rawSegment in text.Split(':'))
        {
            var segment = rawSegment.Trim();
            if (segment.Length == 0)
            {
                continue;
            }

            var equals = segment.IndexOf('=');
            if (equals < 0)
            {
                if (pairs.Count == 0)
                {
                    throw new VideoConfigurationException(
                        $"{encoderName} 的编码器私有参数必须以 key=value 开头（“{segment}”缺少 =）。");
                }

                var previous = pairs[^1];
                pairs[^1] = new KeyValuePair<string, string>(previous.Key, previous.Value + ":" + segment);
                continue;
            }

            AddPrivateParameter(pairs, segment, equals, encoderName);
        }

        if (pairs.Count == 0)
        {
            throw new VideoConfigurationException(
                $"{encoderName} 的编码器私有参数至少需要一个 key=value 项。");
        }

        return pairs;
    }

    private static void AddPrivateParameter(
        List<KeyValuePair<string, string>> pairs,
        string segment,
        int equals,
        string encoderName)
    {
        if (equals == 0)
        {
            throw new VideoConfigurationException(
                $"{encoderName} 的编码器私有参数“{segment}”缺少键名。");
        }

        var key = segment[..equals].Trim();
        if (key.Length == 0 || key.Any(char.IsWhiteSpace))
        {
            throw new VideoConfigurationException(
                $"{encoderName} 的编码器私有参数键名“{key}”不能为空或包含空白。");
        }

        pairs.Add(new KeyValuePair<string, string>(key, segment[(equals + 1)..].Trim()));
    }

    private static string? NormalizeText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NormalizeFilter(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var filter = value.Trim().Trim(',').Trim();
        return filter.Length == 0 ? null : filter;
    }


    private static void ConfigureAudio(FfmpegOutputOptions output, VideoSettings settings)
    {
        switch (settings.Audio)
        {
            case VideoAudioMode.Copy:
                output.CopyAudio();
                break;
            case VideoAudioMode.Aac128:
                output.AudioCodec("aac");
                output.AudioBitrate("128k");
                break;
            case VideoAudioMode.Aac192:
                output.AudioCodec("aac");
                output.AudioBitrate("192k");
                break;
            case VideoAudioMode.Aac320:
                output.AudioCodec("aac");
                output.AudioBitrate("320k");
                break;
            case VideoAudioMode.Opus192:
                output.AudioCodec("libopus");
                output.AudioBitrate("192k");
                break;
            case VideoAudioMode.Remove:
                output.Flag("-an");
                break;
            default:
                throw new VideoConfigurationException($"未知的音频模式：{settings.Audio}。");
        }
    }

    private static void ConfigureContainer(
        FfmpegOutputOptions output,
        VideoSettings settings,
        VideoEncoderDefinition definition)
    {
        if (VideoContainers.SupportsFastStart(settings.Container))
        {
            output.MovFlags("+faststart");
        }

        if (definition.Family == VideoCodecFamily.Hevc && VideoContainers.SupportsFastStart(settings.Container))
        {
            output.VideoTag("hvc1");
        }
    }

    private static void Validate(VideoSettings settings, VideoEncoderDefinition definition, MediaInfo? source)
    {
        if (definition.QualityControl != VideoQualityControl.None
            && (settings.Quality < 0 || settings.Quality > definition.MaxQuality))
        {
            throw new VideoConfigurationException(
                $"质量值 {settings.Quality} 超出范围：{definition.DisplayName} 接受 0-{definition.MaxQuality}，"
                + "数字越小画质越高。");
        }

        if (settings.MaxLongEdge is { } edge && (edge < 2 || settings.Width.HasValue || settings.Height.HasValue))
        {
            throw new VideoConfigurationException("最长边至少为 2 像素，不能与指定宽高同时使用。");
        }

        if (settings.Width is <= 0 || settings.Height is <= 0)
        {
            throw new VideoConfigurationException("缩放尺寸必须大于 0；保持原始尺寸请留空。");
        }

        if (settings.Crop is { } crop)
        {
            if (crop.Width <= 0 || crop.Height <= 0)
            {
                throw new VideoConfigurationException("裁剪宽度和高度必须大于 0。");
            }

            if (crop.X < 0 || crop.Y < 0)
            {
                throw new VideoConfigurationException("裁剪起点不能为负数。");
            }
        }

        if (settings.FrameRate is <= 0 or > 240)
        {
            throw new VideoConfigurationException("目标帧率必须在 0-240 之间；保持原始帧率请留空。");
        }

        if (settings.BitDepth == VideoBitDepthMode.Ten && !definition.SupportsTenBit)
        {
            throw new VideoConfigurationException(
                $"{definition.DisplayName} 不支持 10bit 输出；请改用 HEVC 或 AV1，或把位深设为 8bit/自动。");
        }

        if (!VideoContainers.SupportsVideo(settings.Container, settings.Encoder))
        {
            throw new VideoConfigurationException(
                $"容器 {VideoContainers.DisplayName(settings.Container)} 不支持 {definition.DisplayName}。"
                + VideoContainers.EncoderSuggestion(settings.Container));
        }

        if (VideoContainers.DescribeAudioProblem(
                settings.Container,
                settings.Audio,
                FirstAudioCodec(source),
                sourceProbed: source is not null) is { } audioProblem)
        {
            throw new VideoConfigurationException(audioProblem);
        }

        ValidateAdvanced(settings, definition);
    }

    private static void ValidateAdvanced(VideoSettings settings, VideoEncoderDefinition definition)
    {
        var advanced = settings.Advanced;

        if (advanced.GopFrames is < 0)
        {
            throw new VideoConfigurationException("GOP（关键帧间隔）必须是 0 或更大的帧数；留空表示不覆盖。");
        }

        if (advanced.BFrames is < 0)
        {
            throw new VideoConfigurationException("B 帧数必须是 0 或更大；留空表示不覆盖。");
        }

        if (advanced.ReferenceFrames is < 0)
        {
            throw new VideoConfigurationException("参考帧数必须是 0 或更大；留空表示不覆盖。");
        }

        if (advanced.LookaheadFrames is < 0)
        {
            throw new VideoConfigurationException("lookahead 帧数必须是 0 或更大；留空表示不覆盖。");
        }

        if (advanced.MaxBitrateKbps is <= 0)
        {
            throw new VideoConfigurationException("最大码率必须大于 0 kbps；留空表示不覆盖。");
        }

        if (advanced.BufferSizeKbps is <= 0)
        {
            throw new VideoConfigurationException("缓冲区大小必须大于 0 kbps；留空表示不覆盖。");
        }

        if (advanced.LookaheadFrames is not null
            && settings.Encoder is VideoEncoder.ProRes or VideoEncoder.DnxHr or VideoEncoder.Ffv1)
        {
            throw new VideoConfigurationException(
                $"{definition.DisplayName} 不支持 lookahead；请留空或改用其他编码器。");
        }

        if (!string.IsNullOrWhiteSpace(advanced.EncoderPrivateParameters)
            && !SupportsPrivateParameters(settings.Encoder))
        {
            throw new VideoConfigurationException(
                $"{definition.DisplayName} 不支持编码器私有参数；请改用额外 argv。");
        }
    }

    private static bool SupportsPrivateParameters(VideoEncoder encoder) => encoder
        is VideoEncoder.LibX265
        or VideoEncoder.LibX264
        or VideoEncoder.SvtAv1
        or VideoEncoder.NvencHevc
        or VideoEncoder.NvencH264
        or VideoEncoder.NvencAv1
        or VideoEncoder.AmfHevc
        or VideoEncoder.AmfH264
        or VideoEncoder.AmfAv1
        or VideoEncoder.QsvHevc
        or VideoEncoder.QsvH264
        or VideoEncoder.QsvAv1;

    private static MediaStreamInfo? FirstVideoStream(MediaInfo? source) =>
        source?.Streams?.FirstOrDefault(stream =>
            stream.Kind == MediaStreamKind.Video);

    private static string? FirstAudioCodec(MediaInfo? source) =>
        source?.Streams?.FirstOrDefault(stream => stream.Kind == MediaStreamKind.Audio)?.CodecName;

    private static string BuildTonemapFilter(MediaInfo? source)
    {
        if (source is null)
        {
            throw new VideoConfigurationException(
                "HDR→SDR 需要媒体探测结果：请等待探测完成后再开始。");
        }

        var color = FirstVideoStream(source)?.Color;
        if (color is not { Transfer.Length: > 0, Primaries.Length: > 0, Space.Length: > 0 })
        {
            // Untagged or partially tagged sources have no zscale input description; libplacebo reads
            // the frame metadata instead of failing with "no path between colorspaces".
            return LibplaceboTonemapFilter;
        }

        var range = string.IsNullOrWhiteSpace(color.Range) ? "tv" : color.Range;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"zscale=tin={color.Transfer}:pin={color.Primaries}:min={color.Space}:rin={range}:{TonemapTail}");
    }

    private static bool IsTenBitPixelFormat(string? pixelFormat) =>
        !string.IsNullOrWhiteSpace(pixelFormat)
        && TenBitPixelFormatMarkers.Any(marker =>
            pixelFormat.Contains(marker, StringComparison.OrdinalIgnoreCase));

    private static bool IsHdrTransfer(string? transfer) =>
        !string.IsNullOrWhiteSpace(transfer)
        && (transfer.Equals("smpte2084", StringComparison.OrdinalIgnoreCase)
            || transfer.Equals("arib-std-b67", StringComparison.OrdinalIgnoreCase)
            || transfer.Equals("smpte428", StringComparison.OrdinalIgnoreCase)
            || transfer.Equals("bt2020-10", StringComparison.OrdinalIgnoreCase)
            || transfer.Equals("bt2020-12", StringComparison.OrdinalIgnoreCase));

    private static bool IsBt2020(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.StartsWith("bt2020", StringComparison.OrdinalIgnoreCase);

    private static string? DenoiseFilter(VideoDenoise denoise) => denoise switch
    {
        VideoDenoise.Light => "hqdn3d=2:1.5:3:2.25",
        VideoDenoise.Medium => "hqdn3d=4:3:6:4.5",
        VideoDenoise.Strong => "hqdn3d=6:4.5:9:6.75",
        _ => null,
    };

    private static string? SharpenFilter(VideoSharpen sharpen) => sharpen switch
    {
        VideoSharpen.Light => "unsharp=5:5:0.8:5:5:0",
        VideoSharpen.Medium => "unsharp=5:5:1.2:5:5:0",
        VideoSharpen.Strong => "unsharp=7:7:1.5:7:7:0",
        _ => null,
    };

    private static string? RotationFilter(VideoRotation rotation) => rotation switch
    {
        VideoRotation.Clockwise90 => "transpose=1",
        VideoRotation.CounterClockwise90 => "transpose=2",
        VideoRotation.Rotate180 => "transpose=2,transpose=2",
        VideoRotation.FlipHorizontal => "hflip",
        VideoRotation.FlipVertical => "vflip",
        _ => null,
    };

    private static string X265Preset(VideoSpeed speed) => speed switch
    {
        VideoSpeed.Fast => "faster",
        VideoSpeed.Quality => "slow",
        _ => "medium",
    };

    private static string X264Preset(VideoSpeed speed) => speed switch
    {
        VideoSpeed.Fast => "fast",
        VideoSpeed.Quality => "slow",
        _ => "medium",
    };

    private static string NvencPreset(VideoSpeed speed) => speed switch
    {
        VideoSpeed.Fast => "p4",
        VideoSpeed.Quality => "p7",
        _ => "p6",
    };

    /// <summary>
    /// AMF quality preset by name, not number: the numeric scale differs per encoder
    /// (hevc_amf 0-10 with 0 = quality, h264_amf 0-2 with 2 = quality, av1_amf 0-100 with 0 = high
    /// quality), while <c>speed</c>/<c>balanced</c>/<c>quality</c> mean the same for all three.
    /// </summary>
    private static string AmfQuality(VideoSpeed speed) => speed switch
    {
        VideoSpeed.Fast => "speed",
        VideoSpeed.Quality => "quality",
        _ => "balanced",
    };

    private static string QsvPreset(VideoSpeed speed) => speed switch
    {
        VideoSpeed.Fast => "veryfast",
        VideoSpeed.Quality => "slow",
        _ => "medium",
    };

    private static string SvtAv1Preset(VideoSpeed speed) => speed switch
    {
        VideoSpeed.Fast => "10",
        VideoSpeed.Quality => "6",
        _ => "8",
    };

    private static string Vp9CpuUsed(VideoSpeed speed) => speed switch
    {
        VideoSpeed.Fast => "4",
        VideoSpeed.Quality => "1",
        _ => "2",
    };
}
