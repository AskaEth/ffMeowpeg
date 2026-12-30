using FfMeowpeg.Core.Diagnostics;

namespace FfMeowpeg.Core.Tests.Diagnostics;

public sealed class FfmpegErrorTranslatorTests
{
    private static readonly FfmpegErrorTranslator Translator = new();

    private static readonly (string RuleId, string Stderr)[] Samples =
    [
        ("cli.unrecognized_option", "Unrecognized option 'vsync'."),
        ("cli.missing_argument", "Missing argument for option 'ss'."),
        ("cli.option_not_found", "[AVFormatContext @ 0x1] Option not found"),
        ("cli.trailing_option", "Trailing option(s) found in the command: may be ignored."),
        ("cli.split_args_failed", "Error splitting the argument list: Invalid argument"),
        ("cli.no_output", "At least one output file must be specified"),
        ("cli.unknown_output_format",
            "Unable to choose an output format for 'out.unknown'; use a standard extension for the filename or specify the format with '-f'."),
        ("cli.unknown_output_format", "Unable to find a suitable output format for 'out.unknown'"),
        ("input.not_found", "[in#0 @ 0x1] Error opening input: No such file or directory"),
        ("input.permission_denied", "[in#0 @ 0x1] Error opening input: Permission denied"),
        ("input.is_directory", "[in#0 @ 0x1] Error opening input: Is a directory"),
        ("input.invalid_data_probe", "[in#0 @ 0x1] Invalid data found when processing input"),
        ("input.empty_file", "[in#0 @ 0x1] Error opening input: End of file"),
        ("input.invalid_argument_open", "[in#0 @ 0x1] Error opening input: Invalid argument"),
        ("input.already_exists_prompt", "File 'out.mp4' already exists. Overwrite? [y/N]"),
        ("input.too_many_files", "[in#0 @ 0x1] Error opening input: Too many open files"),
        ("input.arg_list_too_long", "[in#0 @ 0x1] Error opening input: Argument list too long"),
        ("input.device_missing",
            "[dshow @ 0x1] Cannot open video device\n[in#0 @ 0x1] Error: No such file or directory"),
        ("input.device_busy", "[alsa @ 0x1] Device or resource busy"),
        ("input.no_display", "[x11grab @ 0x1] Cannot open display :0.0"),
        ("container.moov_missing", "[mov,mp4,m4a,3gp,3g2,mj2 @ 0x1] moov atom not found"),
        ("container.codec_params_unknown",
            "[mov,mp4,m4a,3gp,3g2,mj2 @ 0x1] Could not find codec parameters for stream 0 (Video: h264): unspecified size"),
        ("container.map_no_streams", "Stream map '0:5' matches no streams."),
        ("container.codec_tag_missing",
            "[mp4 @ 0x1] Could not find tag for codec subrip in stream #2, codec not currently supported in container"),
        ("container.unsupported_codec_id",
            "[in#0 @ 0x1] Unsupported codec with id 12345 for input stream 0"),
        ("container.packet_truncated", "[h264 @ 0x1] Truncating packet of size 1024 to 512"),
        ("container.dts_non_monotonic",
            "[mp4 @ 0x1] Non-monotonous DTS in output stream 0:0; previous: 1000, current: 900; changing to 1001."),
        ("container.bad_interleave",
            "[mp4 @ 0x1] A-V desync due to badly interleaved input, this may take a while"),
        ("container.seek_failed", "[mov,mp4 @ 0x1] Error while seeking to position 12345: Invalid argument"),
        ("decode.stream_failed",
            "[h264 @ 0x1] Error while decoding stream #0:0: Invalid data found when processing input"),
        ("decode.macroblock_error", "[h264 @ 0x1] Error while decoding MB 10 20, bytestream -5"),
        ("decode.aac_channel_element", "[aac @ 0x1] Channel element 2.3 is not allocated"),
        ("decode.nal_invalid", "[h264 @ 0x1] Invalid NAL unit size (0 > 1)"),
        ("decode.hw_surfaces_exhausted", "[h264 @ 0x1] No decoder surfaces left"),
        ("decode.hw_transfer_failed", "[h264 @ 0x1] Failed to transfer data to hw decoder: Invalid argument"),
        ("decode.hwaccel_init_failed",
            "[AVHWDeviceContext @ 0x1] Failed setup for format cuda: hwaccel initialisation returned error."),
        ("decode.device_setup_failed",
            "[AVHWDeviceContext @ 0x1] Device setup failed for decoder on input stream #0:0"),
        ("decode.no_device_for_decoder",
            "[AVHWDeviceContext @ 0x1] No device available for decoder: device type vaapi needed for codec hevc."),
        ("hw.nvidia.lib_missing", "[h264_nvenc @ 0x1] Cannot load nvcuda.dll"),
        ("hw.nvidia.no_capable_device", "[h264_nvenc @ 0x1] No NVENC capable devices found"),
        ("hw.nvidia.nvenc_api_too_old",
            "[hevc_nvenc @ 0x1] Driver does not support the required nvenc API version. Required: 13.0 Found: 12.1"),
        ("hw.nvidia.driver_too_old",
            "[hevc_nvenc @ 0x1] The minimum required Nvidia driver for nvenc is 610.00 or newer"),
        ("hw.nvidia.session_limit", "[h264_nvenc @ 0x1] OpenEncodeSessionEx failed: out of memory (10)"),
        ("hw.nvidia.initialize_encoder_failed", "[h264_nvenc @ 0x1] InitializeEncoder failed: invalid param"),
        ("hw.nvidia.cuvid_failed", "[h264_cuvid @ 0x1] cuvidCreateDecoder failed"),
        ("hw.intel.mfx_session_unsupported", "[hevc_qsv @ 0x1] Error creating a MFX session: -9."),
        ("hw.intel.lib_missing", "[hevc_qsv @ 0x1] Cannot load libmfx"),
        ("hw.intel.d3d11_device_failed", "[d3d11 @ 0x1] Device creation failed: -2147024809"),
        ("hw.amd.amf_dll_missing", "[h264_amf @ 0x1] Cannot load amfrt64.dll"),
        ("hw.amd.amf_init_failed",
            "[h264_amf @ 0x1] CreateComponent(AMFVideoEncoderHW_H264) failed with error 1"),
        ("hw.vaapi.connect_failed",
            "[h264_vaapi @ 0x1] Failed to initialise VAAPI connection: -1 (unknown libva error)."),
        ("hw.vaapi.no_display", "[h264_vaapi @ 0x1] No VA display found for device /dev/dri/renderD128."),
        ("hw.vaapi.profile_unsupported", "[hevc_vaapi @ 0x1] No usable encoding profile found."),
        ("hw.vaapi.upload_failed", "[h264_vaapi @ 0x1] Failed to upload frame: -22."),
        ("hw.generic.pixfmt_convert",
            "[AVFilterGraph @ 0x1] Impossible to convert between the formats supported by the filter 'Parsed_scale_0' and the filter 'auto_scale_0'"),
        ("hw.generic.device_creation_failed", "[AVHWDeviceContext @ 0x1] Device creation failed: -16"),
        ("filter.width_not_even", "[libx264 @ 0x1] width not divisible by 2 (1919x1080)"),
        ("filter.height_not_even", "[libx264 @ 0x1] height not divisible by 2 (1920x1079)"),
        ("filter.no_such_filter", "[AVFilterGraph @ 0x1] No such filter: 'foo'"),
        ("filter.unconnected_output", "[AVFilterGraph @ 0x1] Filter scale has an unconnected output"),
        ("filter.init_complex_failed", "[AVFilterGraph @ 0x1] Error initializing complex filters."),
        ("filter.reinit_failed", "[AVFilterGraph @ 0x1] Error reinitializing filters!"),
        ("filter.expression_invalid", "[AVFilterGraph @ 0x1] Invalid expression in filter '...': undefined constant"),
        ("filter.oom", "[AVFilterGraph @ 0x1] Error while filtering: Out of memory"),
        ("encoder.unknown_encoder", "Unknown encoder 'foo'"),
        ("encoder.unknown_decoder", "Unknown decoder 'foo'"),
        ("encoder.auto_selection_failed",
            "[out#0/mp4 @ 0x1] Automatic encoder selection failed for output stream #0:0"),
        ("encoder.open_failed_generic",
            "Error while opening encoder for output stream #0:0 - maybe incorrect parameters such as bit_rate, rate, width or height"),
        ("encoder.mb_rate_level", "[libx264 @ 0x1] MB rate (2448000) > level limit (2073600)"),
        ("encoder.bitrate_low_unit", "[libx264 @ 0x1] bitrate 10 is extremely low, maybe you mean k"),
        ("encoder.x265_unknown_option", "[libx265 @ 0x1] x265 [error]: Unknown option: foo"),
        ("encoder.svtav1_init_failed", "[libsvtav1 @ 0x1] Svt[error]: Instance 1: invalid parameter"),
        ("encoder.aom_init_failed", "[libaom-av1 @ 0x1] Failed to initialize encoder: Invalid parameter"),
        ("encoder.common_init_failed",
            "Error initializing output stream 0:0 -- Error while opening encoder for output stream #0:0 - maybe incorrect parameters such as bit_rate, rate, width or height\nConversion failed!"),
        ("mux.open_output_failed",
            "[out#0/mp4 @ 0x1] Error opening output file out.mp4.\nError opening output files: Permission denied"),
        ("mux.no_space", "[out#0/mp4 @ 0x1] Error writing trailer: No space left on device"),
        ("mux.write_trailer_failed",
            "[out#0/mp4 @ 0x1] Error writing trailer of out.mp4: Invalid argument"),
        ("mux.write_header_failed",
            "[out#0/mp4 @ 0x1] Could not write header for output file #0 (incorrect codec parameters ?): Invalid argument"),
        ("mux.non_seekable", "[out#0/mp4 @ 0x1] muxer does not support non seekable output"),
        ("mux.no_stream", "[out#0/mp4 @ 0x1] Output file #0 does not contain any stream"),
        ("mux.broken_pipe", "[out#0/mp4 @ 0x1] av_interleaved_write_frame(): Broken pipe"),
        ("mux.write_frame_failed", "[out#0/mp4 @ 0x1] av_interleaved_write_frame(): Input/output error"),
        ("net.protocol_not_found", "[https @ 0x1] Protocol not found: 'htps'"),
        ("net.http_4xx", "[https @ 0x1] Server returned 403 Forbidden (access denied)"),
        ("net.http_429", "[https @ 0x1] HTTP error 429 Too Many Requests"),
        ("net.http_5xx", "[https @ 0x1] Server returned 500 Internal Server Error"),
        ("net.rtsp_describe_failed", "[rtsp @ 0x1] method DESCRIBE failed: 404 Not Found"),
        ("net.rtsp_setup_failed", "[rtsp @ 0x1] method SETUP failed: 461 Unsupported Transport"),
        ("net.connection_refused", "[tcp @ 0x1] Connection refused"),
        ("net.timeout", "[tcp @ 0x1] Connection timed out"),
        ("net.reset_by_peer", "[tcp @ 0x1] Connection reset by peer"),
        ("net.not_media", "[https @ 0x1] Error while decoding: Invalid data found when processing input"),
        ("sys.oom", "Cannot allocate memory"),
        ("sys.killed", "Killed"),
        ("sys.segfault", "Segmentation fault (core dumped)"),
        ("sys.pulse_failed", "[pulse @ 0x1] pa_context_connect() failed: No such file or directory"),
        ("fatal.conversion_failed", "Conversion failed!"),
        ("mux.too_many_packets", "Too many packets buffered for output stream 0:1."),
        ("decode.submit_packet_failed",
            "[h264 @ 0x1] Error submitting packet to decoder: Invalid data found when processing input"),
        ("encoder.pix_fmt_incompatible",
            "[libx264 @ 0x1] Incompatible pixel format 'yuv420p10le' for codec 'libx264'"),
        ("sys.path_too_long",
            "[out#0/mp4 @ 0x1] Error opening output file C:\\long\\path\\out.mp4: File name too long"),
        ("mux.output_path_invalid",
            "[out#0/mp4 @ 0x1] Error opening output file D:\\bad?.mp4.\nError opening output files: Invalid argument"),
        ("mux.output_empty",
            "[out#0/mp4 @ 0x1] Output file is empty, nothing was encoded (check -ss / -t / -frames parameters if used)"),
        ("hw.amd.amf_tenbit_driver_too_old",
            "[hevc_amf @ 0x1] 10-bit encoder is not supported by AMD GPU drivers versions lower than 23.30."),
        ("container.webm_codec_unsupported",
            "[webm @ 0x1] Only VP8 or VP9 or AV1 video and Vorbis or Opus audio and WebVTT subtitles are supported for WebM."),
        ("encoder.invalid_profile", "[libx264 @ 0x1] Invalid profile: main10"),
    ];

    public static IEnumerable<object[]> RuleSamples =>
        Samples.Select(sample => new object[] { sample.RuleId, sample.Stderr });

    [Fact]
    public void EmbeddedRules_LoadAndCoverEveryRule()
    {
        Assert.Equal(105, Translator.RuleCount);
        Assert.Equal(Translator.RuleIds.Count, Translator.RuleIds.Distinct(StringComparer.Ordinal).Count());

        var covered = Samples
            .Select(sample => sample.RuleId)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        var expected = Translator.RuleIds
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expected, covered);
    }

    [Theory]
    [MemberData(nameof(RuleSamples))]
    public void Translate_SelectsTheExpectedRule(string expectedRuleId, string standardError)
    {
        var translation = Translator.TranslateDetailed(-1, standardError);

        Assert.Equal(expectedRuleId, translation.RuleId);
        Assert.False(string.IsNullOrWhiteSpace(translation.Info.Title));
        Assert.False(string.IsNullOrWhiteSpace(translation.Info.Explanation));
        Assert.False(string.IsNullOrWhiteSpace(translation.Info.Suggestion));
    }

    [Fact]
    public void Translate_MessageContainsTitleSuggestionAndRawTail()
    {
        var info = Translator.Translate(
            -1,
            "[h264_nvenc @ 0x1] Cannot load nvcuda.dll\nConversion failed!");

        Assert.Contains("NVIDIA", info.Title);
        Assert.Contains("安装或更新 NVIDIA 驱动", info.Suggestion);
        Assert.Contains("Cannot load nvcuda.dll", info.RawTail);

        var message = info.ToMessage();
        Assert.Contains(info.Title, message);
        Assert.Contains(info.Suggestion, message);
        Assert.Contains(info.RawTail, message);
    }

    [Fact]
    public void Translate_ReplacesNamedGroupsInChineseCopy()
    {
        var info = Translator.Translate(-1, "[libx264 @ 0x1] Invalid profile: main10");

        Assert.Contains("main10", info.Title);
        Assert.Contains("main10", info.Explanation);
        Assert.DoesNotContain("{profile}", info.Title);
        Assert.DoesNotContain("{profile}", info.Explanation);
    }

    public static TheoryData<string, string> WarningsFollowedByFatal { get; } = new()
    {
        {
            "cli.trailing_option",
            "Trailing option(s) found in the command: may be ignored.\nConversion failed!"
        },
        {
            "container.packet_truncated",
            "[h264 @ 0x1] Truncating packet of size 1024 to 512\nConversion failed!"
        },
        {
            "container.dts_non_monotonic",
            "[mp4 @ 0x1] Non-monotonous DTS in output stream 0:0; previous: 1000, current: 900; changing to 1001.\nConversion failed!"
        },
    };

    [Theory]
    [MemberData(nameof(WarningsFollowedByFatal))]
    public void Translate_WarningAloneWithFatalDoesNotBecomeTheCause(string warningRuleId, string standardError)
    {
        var translation = Translator.TranslateDetailed(-1, standardError);

        Assert.NotEqual(warningRuleId, translation.RuleId);
        Assert.Equal("fatal.conversion_failed", translation.RuleId);
        Assert.DoesNotContain("Conversion failed", translation.Info.RawTail);
    }

    [Fact]
    public void Translate_ErrorBeatsWarningEvenWithoutFatal()
    {
        var translation = Translator.TranslateDetailed(
            -1,
            "File 'out.mp4' already exists. Overwrite? [y/N]\n"
            + "Error while opening encoder for output stream #0:0 - maybe incorrect parameters such as bit_rate, rate, width or height");

        Assert.Equal("encoder.open_failed_generic", translation.RuleId);
    }

    [Fact]
    public void Translate_FatalPrefersUpstreamErrorOverLowerPriorityWarning()
    {
        var translation = Translator.TranslateDetailed(
            -1,
            "File 'out.mp4' already exists. Overwrite? [y/N]\n"
            + "Error while opening encoder for output stream #0:0 - maybe incorrect parameters such as bit_rate, rate, width or height\n"
            + "Conversion failed!");

        Assert.Equal("encoder.open_failed_generic", translation.RuleId);
    }

    [Fact]
    public void Translate_FatalRootCausePrefersNearestErrorWithinWindow()
    {
        var lines = new List<string> { "Unknown encoder 'foo'" };
        lines.AddRange(Enumerable.Range(0, 44).Select(index => $"note line {index}"));
        lines.Add(
            "Error while opening encoder for output stream #0:0 - maybe incorrect parameters such as bit_rate, rate, width or height");
        lines.Add("Conversion failed!");

        var translation = Translator.TranslateDetailed(-1, string.Join("\n", lines));

        Assert.Equal("encoder.open_failed_generic", translation.RuleId);
    }

    [Fact]
    public void Translate_WarningWithoutFatalStillWins()
    {
        var translation = Translator.TranslateDetailed(
            -1,
            "Trailing option(s) found in the command: may be ignored.");

        Assert.Equal("cli.trailing_option", translation.RuleId);
    }

    [Fact]
    public void Translate_UnknownFatalKeepsNonFatalRawTail()
    {
        var translation = Translator.TranslateDetailed(
            1,
            "mystery condition 42\n[foo @ 0x1] unclassified anomaly\nConversion failed!");

        Assert.Equal("fatal.conversion_failed", translation.RuleId);
        Assert.Equal("unclassified anomaly", translation.Info.RawTail);
        Assert.DoesNotContain("Conversion failed", translation.Info.RawTail);
    }

    [Fact]
    public void Translate_UnknownErrorFallsBackAndKeepsRawTail()
    {
        var translation = Translator.TranslateDetailed(7, "mystery condition 42\n[foo @ 0x1] unclassified anomaly");

        Assert.Null(translation.RuleId);
        Assert.Contains("任务失败", translation.Info.Title);
        Assert.Contains("7", translation.Info.Title);
        Assert.Equal("unclassified anomaly", translation.Info.RawTail);
        Assert.Contains("unclassified anomaly", translation.Info.ToMessage());
    }

    [Fact]
    public void Translate_EmptyStderrDoesNotThrow()
    {
        var translation = Translator.TranslateDetailed(1, "   \n\n");

        Assert.Null(translation.RuleId);
        Assert.Contains("任务失败", translation.Info.Title);
        Assert.Equal(string.Empty, translation.Info.RawTail);
    }

    [Fact]
    public void Translate_CorruptRuleJsonDegradesToGenericMessage()
    {
        var translator = new FfmpegErrorTranslator("{ this is not valid rule json");

        Assert.Equal(0, translator.RuleCount);
        var info = translator.Translate(3, "mystery failure");
        Assert.Contains("任务失败", info.Title);
        Assert.Equal("mystery failure", info.RawTail);
    }

    [Fact]
    public void Translate_ModuleRuleRequiresComponentTag()
    {
        var translation = Translator.TranslateDetailed(-1, "x265 [error]: Unknown option: foo");

        Assert.NotEqual("encoder.x265_unknown_option", translation.RuleId);
    }

    [Fact]
    public void Translate_NotLineVetoesFileRule()
    {
        var translation = Translator.TranslateDetailed(-1, "/dev/dri/renderD128: No such file or directory");

        Assert.Null(translation.RuleId);
    }

    [Fact]
    public void Translate_LinePatternsAreOr()
    {
        var translation = Translator.TranslateDetailed(-1, "Error while seeking to position 12345");

        Assert.Equal("container.seek_failed", translation.RuleId);
    }

    [Fact]
    public void Translate_LineAndAnyLineMayMatchDifferentLines()
    {
        var translation = Translator.TranslateDetailed(
            -1,
            "[dshow @ 0x1] Cannot open video device\n[in#0 @ 0x1] Error: No such file or directory");

        Assert.Equal("input.device_missing", translation.RuleId);
    }

    [Fact]
    public void Translate_TruncatesVeryLongRawTail()
    {
        var info = Translator.Translate(1, new string('x', 500));

        Assert.Equal(241, info.RawTail.Length);
        Assert.EndsWith("…", info.RawTail);
    }
}
