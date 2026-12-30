namespace FfMeowpeg.Core.Tests.Encoders;

internal static class CatalogSamples
{
    // Captured from ffmpeg 8.1.1 -hide_banner -encoders (table excerpt).
    public const string Encoders = """
        Encoders:
         V..... = Video
         A..... = Audio
         S..... = Subtitle
         .F.... = Frame-level multithreading
         ..S... = Slice-level multithreading
         ...X.. = Codec is experimental
         ....B. = Supports draw_horiz_band
         .....D = Supports direct rendering method 1
         ------
         V....D a64multi             Multicolor charset for Commodore 64 (codec a64_multi)
         V....D libx264              libx264 H.264 / AVC / MPEG-4 AVC / MPEG-4 part 10 (codec h264)
         V....D libx265              libx265 H.265 / HEVC (codec hevc)
         V..... libsvtav1            SVT-AV1(Scalable Video Technology for AV1) encoder (codec av1)
         V....D av1_nvenc            NVIDIA NVENC av1 encoder (codec av1)
         V....D h264_nvenc           NVIDIA NVENC H.264 encoder (codec h264)
         V....D hevc_nvenc           NVIDIA NVENC hevc encoder (codec hevc)
         V..... h264_qsv             H.264 / AVC / MPEG-4 AVC / MPEG-4 part 10 (Intel Quick Sync Video acceleration) (codec h264)
         V..... hevc_qsv             HEVC (Intel Quick Sync Video acceleration) (codec hevc)
         V....D h264_amf             AMD AMF H.264 Encoder (codec h264)
         V....D hevc_amf             AMD AMF HEVC encoder (codec hevc)
         V....D hevc_vaapi           H.265/HEVC (VAAPI) (codec hevc)
         A....D aac                  AAC (Advanced Audio Coding)
         A....D libopus              libopus Opus (codec opus)
         A....D libmp3lame           libmp3lame MP3 (MPEG audio layer 3) (codec mp3)
         S..... srt                  SubRip subtitle
        """;

    // Captured from ffmpeg 8.1.1 -hide_banner -filters (table excerpt).
    public const string Filters = """
        Filters:
          T.. = Timeline support
          .S. = Slice threading
          A = Audio input/output
          V = Video input/output
          N = Dynamic number and/or type of input/output
          | = Source or sink filter
          ------
         TS aap               AA->A      Apply Affine Projection algorithm to first audio stream.
         .. abench            A->A       Benchmark part of a filtergraph.
         .. acompressor       A->A       Audio compressor.
         TS adeclick          A->A       Remove impulsive noise from input audio.
         .S acrossover        A->N       Split audio into per-bands streams.
         .. afade             A->A       Fade in/out input audio.
         .. buffersink         N->V       Buffer video frames, and make them available to the end of the filter graph.
         .. scale             V->V       Scale the input video size and/or convert the image format.
         .. subtitles         V->V       Render text subtitles onto input video using the libass library.
         TS zscale            V->V       Apply resizing, colorspace and bit depth conversion.
        """;

    // Captured from ffmpeg 8.1.1 -hide_banner -hwaccels.
    public const string HardwareAccelerations = """
        Hardware acceleration methods:
        cuda
        vaapi
        dxva2
        qsv
        d3d11va
        opencl
        vulkan
        d3d12va
        amf
        """;
}
