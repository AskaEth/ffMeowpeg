namespace FfMeowpeg.Core.Tests.Inspector;

/// <summary>
/// Output captured from ffprobe 8.1.1 with the inspector flag set
/// (<c>-print_format json -show_format -show_streams -show_chapters -show_programs -show_error</c>).
/// </summary>
internal static class InspectionSamples
{
    // libx265 Main 10, yuv420p10le, BT.2020 / PQ. ffprobe reports no bits_per_raw_sample here,
    // so the parser has to derive 10 bit from the pixel format.
    public const string TenBitHdrVideo = """
        {
            "programs": [],
            "streams": [
                {
                    "index": 0,
                    "codec_name": "hevc",
                    "codec_long_name": "H.265 / HEVC (High Efficiency Video Coding)",
                    "profile": "Main 10",
                    "codec_type": "video",
                    "codec_tag_string": "hvc1",
                    "codec_tag": "0x31637668",
                    "width": 1280,
                    "height": 720,
                    "coded_width": 1280,
                    "coded_height": 720,
                    "has_b_frames": 2,
                    "sample_aspect_ratio": "1:1",
                    "display_aspect_ratio": "16:9",
                    "pix_fmt": "yuv420p10le",
                    "level": 93,
                    "color_range": "tv",
                    "color_space": "bt2020nc",
                    "color_transfer": "smpte2084",
                    "color_primaries": "bt2020",
                    "chroma_location": "left",
                    "field_order": "progressive",
                    "r_frame_rate": "24000/1001",
                    "avg_frame_rate": "24000/1001",
                    "time_base": "1/24000",
                    "start_time": "0.000000",
                    "duration": "2.002000",
                    "bit_rate": "1560747",
                    "nb_frames": "48",
                    "disposition": {
                        "default": 1,
                        "attached_pic": 0
                    },
                    "tags": {
                        "language": "und",
                        "handler_name": "VideoHandler",
                        "encoder": "Lavc62.28.101 libx265"
                    }
                }
            ],
            "chapters": [],
            "format": {
                "filename": "sample10bit.mp4",
                "nb_streams": 1,
                "nb_programs": 0,
                "format_name": "mov,mp4,m4a,3gp,3g2,mj2",
                "format_long_name": "QuickTime / MOV",
                "start_time": "0.000000",
                "duration": "2.002000",
                "size": "394503",
                "bit_rate": "1576435",
                "probe_score": 100,
                "tags": {
                    "major_brand": "isom",
                    "minor_version": "512",
                    "compatible_brands": "isomiso2mp41",
                    "encoder": "Lavf62.12.101"
                }
            }
        }
        """;

    // sample10bit.mp4 remuxed with -display_rotation 90.
    public const string RotatedVideo = """
        {
            "programs": [],
            "streams": [
                {
                    "index": 0,
                    "codec_name": "h264",
                    "codec_type": "video",
                    "width": 640,
                    "height": 360,
                    "pix_fmt": "yuv420p",
                    "avg_frame_rate": "30000/1001",
                    "r_frame_rate": "30000/1001",
                    "side_data_list": [
                        {
                            "side_data_type": "Display Matrix",
                            "displaymatrix": "\n00000000:            0      -65536           0\n00000001:        65536           0           0\n00000002:            0           0  1073741824\n",
                            "rotation": 90
                        }
                    ],
                    "disposition": {
                        "default": 1
                    }
                }
            ],
            "chapters": [],
            "format": {
                "nb_streams": 1,
                "format_name": "mov,mp4,m4a,3gp,3g2,mj2",
                "duration": "1.968633",
                "size": "494122"
            }
        }
        """;

    // AAC in Matroska, stream language tag present.
    public const string AudioMka = """
        {
            "programs": [],
            "streams": [
                {
                    "index": 0,
                    "codec_name": "aac",
                    "codec_long_name": "AAC (Advanced Audio Coding)",
                    "profile": "LC",
                    "codec_type": "audio",
                    "codec_tag_string": "[0][0][0][0]",
                    "sample_fmt": "fltp",
                    "sample_rate": "44100",
                    "channels": 1,
                    "channel_layout": "mono",
                    "bits_per_sample": 0,
                    "r_frame_rate": "0/0",
                    "avg_frame_rate": "0/0",
                    "start_time": "0.000000",
                    "duration": "2.023000",
                    "disposition": {
                        "default": 0,
                        "forced": 0,
                        "attached_pic": 0
                    },
                    "tags": {
                        "language": "jpn",
                        "ENCODER": "Lavc62.28.101 aac",
                        "DURATION": "00:00:02.023000000"
                    }
                }
            ],
            "chapters": [],
            "format": {
                "filename": "audio.mka",
                "nb_streams": 1,
                "nb_programs": 0,
                "format_name": "matroska,webm",
                "format_long_name": "Matroska / WebM",
                "start_time": "0.000000",
                "duration": "2.023000",
                "size": "25676",
                "bit_rate": "101536",
                "probe_score": 100,
                "tags": {
                    "title": "Japanese tone",
                    "ENCODER": "Lavf62.12.101"
                }
            }
        }
        """;

    // ffprobe of a single PNG still image.
    public const string ImagePng = """
        {
            "programs": [],
            "streams": [
                {
                    "index": 0,
                    "codec_name": "png",
                    "codec_long_name": "PNG (Portable Network Graphics) image",
                    "codec_type": "video",
                    "codec_tag_string": "[0][0][0][0]",
                    "width": 320,
                    "height": 200,
                    "pix_fmt": "rgb24",
                    "level": -99,
                    "color_range": "pc",
                    "color_space": "gbr",
                    "r_frame_rate": "25/1",
                    "avg_frame_rate": "25/1",
                    "disposition": {
                        "default": 0,
                        "attached_pic": 0
                    }
                }
            ],
            "chapters": [],
            "format": {
                "filename": "image.png",
                "nb_streams": 1,
                "format_name": "png_pipe",
                "format_long_name": "piped png sequence",
                "size": "684",
                "probe_score": 99
            }
        }
        """;

    // ffprobe of a single JPEG still image (ffmpeg testsrc2, one frame). The image2 demuxer reports the
    // stream as codec_type=video/mjpeg with a synthetic 25/1 frame rate, a 0.04 s duration and a container
    // bit_rate derived from the file size: all three are meaningless for a still.
    public const string ImageJpeg = """
        {
            "programs": [],
            "streams": [
                {
                    "index": 0,
                    "codec_name": "mjpeg",
                    "codec_long_name": "Motion JPEG",
                    "profile": "Baseline",
                    "codec_type": "video",
                    "codec_tag_string": "[0][0][0][0]",
                    "width": 320,
                    "height": 200,
                    "pix_fmt": "yuvj420p",
                    "color_range": "pc",
                    "color_space": "bt470bg",
                    "r_frame_rate": "25/1",
                    "avg_frame_rate": "25/1",
                    "time_base": "1/25",
                    "start_pts": 0,
                    "start_time": "0.000000",
                    "duration_ts": 1,
                    "duration": "0.040000",
                    "bits_per_raw_sample": "8",
                    "disposition": {
                        "default": 0,
                        "attached_pic": 0
                    }
                }
            ],
            "chapters": [],
            "format": {
                "filename": "still.jpg",
                "nb_streams": 1,
                "nb_programs": 0,
                "format_name": "image2",
                "format_long_name": "image2 sequence",
                "start_time": "0.000000",
                "duration": "0.040000",
                "size": "8728",
                "bit_rate": "1745600",
                "probe_score": 50
            }
        }
        """;

    // ffprobe of a 10-frame animated GIF: nb_frames > 1 and a 1 s duration, so it must stay a video.
    public const string AnimatedGif = """
        {
            "programs": [],
            "streams": [
                {
                    "index": 0,
                    "codec_name": "gif",
                    "codec_long_name": "CompuServe GIF (Graphics Interchange Format)",
                    "codec_type": "video",
                    "codec_tag_string": "[0][0][0][0]",
                    "width": 160,
                    "height": 120,
                    "pix_fmt": "bgra",
                    "r_frame_rate": "10/1",
                    "avg_frame_rate": "10/1",
                    "time_base": "1/100",
                    "start_pts": 0,
                    "start_time": "0.000000",
                    "duration_ts": 100,
                    "duration": "1.000000",
                    "nb_frames": "10",
                    "disposition": {
                        "default": 0,
                        "attached_pic": 0
                    }
                }
            ],
            "chapters": [],
            "format": {
                "filename": "anim.gif",
                "nb_streams": 1,
                "nb_programs": 0,
                "format_name": "gif",
                "format_long_name": "CompuServe Graphics Interchange Format (GIF)",
                "start_time": "0.000000",
                "duration": "1.000000",
                "size": "26520",
                "bit_rate": "212160",
                "probe_score": 100
            }
        }
        """;

    // A faststart MP4 truncated mid-packet. With -show_error ffprobe exits 1 but still prints the complete
    // format/streams document plus the error object, which is exactly the shape that used to be discarded.
    public const string TruncatedMp4 = """
        {
            "programs": [],
            "streams": [
                {
                    "index": 0,
                    "codec_name": "mpeg4",
                    "codec_long_name": "MPEG-4 part 2",
                    "profile": "Simple Profile",
                    "level": 1,
                    "codec_type": "video",
                    "codec_tag_string": "mp4v",
                    "codec_tag": "0x7634706d",
                    "width": 320,
                    "height": 200,
                    "pix_fmt": "yuv420p",
                    "r_frame_rate": "10/1",
                    "avg_frame_rate": "10/1",
                    "time_base": "1/10240",
                    "start_pts": 0,
                    "start_time": "0.000000",
                    "duration_ts": 20480,
                    "duration": "2.000000",
                    "bit_rate": "374744",
                    "nb_frames": "20",
                    "disposition": {
                        "default": 1,
                        "attached_pic": 0
                    },
                    "tags": {
                        "language": "und",
                        "handler_name": "VideoHandler",
                        "encoder": "Lavc63.24.100 mpeg4"
                    }
                }
            ],
            "chapters": [],
            "format": {
                "filename": "trunc.mp4",
                "nb_streams": 1,
                "nb_programs": 0,
                "format_name": "mov,mp4,m4a,3gp,3g2,mj2",
                "format_long_name": "QuickTime / MOV",
                "start_time": "0.000000",
                "duration": "2.000000",
                "size": "56800",
                "bit_rate": "227200",
                "probe_score": 100
            },
            "error": {
                "code": -1094995529,
                "string": "Invalid data found when processing input"
            }
        }
        """;

    public const string TruncatedMp4StandardError =
        "[mov,mp4,m4a,3gp,3g2,mj2 @ 00000197089e6480] moov atom not found\n"
        + "trunc.mp4: Invalid data found when processing input\n";

    // ffprobe of an SRT file: format-only document with a subtitle stream.
    public const string SubtitleSrt = """
        {
            "programs": [],
            "streams": [
                {
                    "index": 0,
                    "codec_name": "subrip",
                    "codec_long_name": "SubRip subtitle",
                    "codec_type": "subtitle",
                    "codec_tag_string": "[0][0][0][0]",
                    "r_frame_rate": "0/0",
                    "avg_frame_rate": "0/0",
                    "time_base": "1/1000",
                    "disposition": {
                        "default": 0,
                        "forced": 0,
                        "attached_pic": 0
                    }
                }
            ],
            "chapters": [],
            "format": {
                "filename": "sub.srt",
                "nb_streams": 1,
                "nb_programs": 0,
                "format_name": "srt",
                "format_long_name": "SubRip subtitle",
                "size": "47",
                "probe_score": 100
            }
        }
        """;

    // Matroska with two chapters plus one video and one audio stream.
    public const string ChaptersMkv = """
        {
            "programs": [],
            "streams": [
                {
                    "index": 0,
                    "codec_name": "h264",
                    "profile": "Constrained Baseline",
                    "codec_type": "video",
                    "width": 320,
                    "height": 240,
                    "pix_fmt": "yuv420p",
                    "level": 13,
                    "color_range": "tv",
                    "avg_frame_rate": "25/1",
                    "r_frame_rate": "25/1",
                    "bits_per_raw_sample": "8",
                    "disposition": {
                        "default": 0
                    },
                    "tags": {
                        "ENCODER": "Lavc62.28.101 libx264"
                    }
                },
                {
                    "index": 1,
                    "codec_name": "aac",
                    "profile": "LC",
                    "codec_type": "audio",
                    "sample_fmt": "fltp",
                    "sample_rate": "44100",
                    "channels": 1,
                    "channel_layout": "mono",
                    "bits_per_sample": 0,
                    "disposition": {
                        "default": 0
                    },
                    "tags": {
                        "language": "jpn"
                    }
                }
            ],
            "chapters": [
                {
                    "id": 1,
                    "time_base": "1/1000000000",
                    "start": 0,
                    "start_time": "0.000000",
                    "end": 1000000000,
                    "end_time": "1.000000",
                    "tags": {
                        "title": "Intro"
                    }
                },
                {
                    "id": 2,
                    "time_base": "1/1000000000",
                    "start": 1000000000,
                    "start_time": "1.000000",
                    "end": 2000000000,
                    "end_time": "2.000000",
                    "tags": {
                        "title": "Body"
                    }
                }
            ],
            "format": {
                "filename": "chapters.mkv",
                "nb_streams": 2,
                "nb_programs": 0,
                "format_name": "matroska,webm",
                "format_long_name": "Matroska / WebM",
                "start_time": "0.000000",
                "duration": "2.023000",
                "size": "193832",
                "bit_rate": "766513",
                "probe_score": 100,
                "tags": {
                    "ENCODER": "Lavf62.12.101"
                }
            }
        }
        """;

    // Real ffprobe 9.1 output for an animated APNG (ffmpeg -f lavfi -i testsrc2 -t 1 -f apng anim.png):
    // format/codec "apng", avg_frame_rate 10/1, and deliberately NO nb_frames and NO duration.
    public const string AnimatedApng = """
        {
            "programs": [],
            "streams": [
                {
                    "index": 0,
                    "codec_name": "apng",
                    "codec_long_name": "APNG (Animated Portable Network Graphics) image",
                    "codec_type": "video",
                    "codec_tag_string": "[0][0][0][0]",
                    "codec_tag": "0x0000",
                    "width": 160,
                    "height": 120,
                    "coded_width": 160,
                    "coded_height": 120,
                    "has_b_frames": 0,
                    "sample_aspect_ratio": "1:1",
                    "display_aspect_ratio": "4:3",
                    "pix_fmt": "rgb24",
                    "color_range": "pc",
                    "color_space": "gbr",
                    "r_frame_rate": "10/1",
                    "avg_frame_rate": "10/1",
                    "time_base": "1/100000",
                    "extradata_size": 66,
                    "disposition": {
                        "default": 0,
                        "attached_pic": 0
                    }
                }
            ],
            "chapters": [],
            "format": {
                "filename": "anim.png",
                "nb_streams": 1,
                "format_name": "apng",
                "format_long_name": "Animated Portable Network Graphics",
                "size": "30592",
                "probe_score": 100
            }
        }
        """;

    // Real ffprobe 9.1 output for an animated WebP (libwebp_anim): format/codec "webp_anim",
    // avg_frame_rate 10/1, no nb_frames and no duration either.
    public const string AnimatedWebp = """
        {
            "programs": [],
            "streams": [
                {
                    "index": 0,
                    "codec_name": "webp_anim",
                    "codec_long_name": "Animated WebP",
                    "codec_type": "video",
                    "codec_tag_string": "[0][0][0][0]",
                    "codec_tag": "0x0000",
                    "width": 160,
                    "height": 120,
                    "pix_fmt": "argb",
                    "r_frame_rate": "10/1",
                    "avg_frame_rate": "10/1",
                    "time_base": "1/1000",
                    "start_pts": 0,
                    "start_time": "0.000000",
                    "disposition": {
                        "default": 0,
                        "attached_pic": 0
                    }
                }
            ],
            "chapters": [],
            "format": {
                "filename": "anim.webp",
                "nb_streams": 1,
                "format_name": "webp_anim",
                "format_long_name": "Animated WebP",
                "start_time": "0.000000",
                "size": "24952",
                "probe_score": 100
            }
        }
        """;

    // ffmpeg writes a single-frame APNG as an ordinary PNG: ffprobe reports png_pipe / codec png
    // (avg_frame_rate 25/1), which must still classify as a still image.
    public const string SingleFramePng = """
        {
            "programs": [],
            "streams": [
                {
                    "index": 0,
                    "codec_name": "png",
                    "codec_long_name": "PNG (Portable Network Graphics) image",
                    "codec_type": "video",
                    "codec_tag_string": "[0][0][0][0]",
                    "codec_tag": "0x0000",
                    "width": 160,
                    "height": 120,
                    "pix_fmt": "rgb24",
                    "color_range": "pc",
                    "color_space": "gbr",
                    "r_frame_rate": "25/1",
                    "avg_frame_rate": "25/1",
                    "time_base": "1/25",
                    "disposition": {
                        "default": 0,
                        "attached_pic": 0
                    }
                }
            ],
            "chapters": [],
            "format": {
                "filename": "single_apng.png",
                "nb_streams": 1,
                "format_name": "png_pipe",
                "format_long_name": "piped png sequence",
                "size": "3213",
                "probe_score": 99
            }
        }
        """;
}
