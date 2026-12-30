namespace FfMeowpeg.Core.Tests.Media;

internal static class MediaSamples
{
    // ffprobe 8.1.1 -print_format json -show_format -show_streams sample8.mp4
    // (testsrc2 + sine, libx264 yuv420p 8-bit, AAC)
    public const string EightBitMp4 = """
        {
            "streams": [
                {
                    "index": 0,
                    "codec_name": "h264",
                    "codec_long_name": "H.264 / AVC / MPEG-4 AVC / MPEG-4 part 10",
                    "profile": "Constrained Baseline",
                    "codec_type": "video",
                    "codec_tag_string": "avc1",
                    "codec_tag": "0x31637661",
                    "mime_codec_string": "avc1.42c01e",
                    "width": 640,
                    "height": 360,
                    "coded_width": 640,
                    "coded_height": 360,
                    "has_b_frames": 0,
                    "sample_aspect_ratio": "1:1",
                    "display_aspect_ratio": "16:9",
                    "pix_fmt": "yuv420p",
                    "level": 30,
                    "chroma_location": "left",
                    "field_order": "progressive",
                    "is_avc": "true",
                    "nal_length_size": "4",
                    "id": "0x1",
                    "r_frame_rate": "30000/1001",
                    "avg_frame_rate": "30000/1001",
                    "time_base": "1/30000",
                    "start_pts": 0,
                    "start_time": "0.000000",
                    "duration_ts": 59059,
                    "duration": "1.968633",
                    "bit_rate": "1895832",
                    "bits_per_raw_sample": "8",
                    "nb_frames": "59",
                    "extradata_size": 38,
                    "disposition": {
                        "default": 1,
                        "dub": 0,
                        "original": 0,
                        "comment": 0,
                        "lyrics": 0,
                        "karaoke": 0,
                        "forced": 0,
                        "hearing_impaired": 0,
                        "visual_impaired": 0,
                        "clean_effects": 0,
                        "attached_pic": 0,
                        "timed_thumbnails": 0,
                        "non_diegetic": 0,
                        "captions": 0,
                        "descriptions": 0,
                        "metadata": 0,
                        "dependent": 0,
                        "still_image": 0,
                        "multilayer": 0
                    },
                    "tags": {
                        "language": "und",
                        "handler_name": "VideoHandler",
                        "encoder": "Lavc62.28.101 libx264"
                    }
                },
                {
                    "index": 1,
                    "codec_name": "aac",
                    "codec_long_name": "AAC (Advanced Audio Coding)",
                    "profile": "LC",
                    "codec_type": "audio",
                    "codec_tag_string": "mp4a",
                    "codec_tag": "0x6134706d",
                    "mime_codec_string": "mp4a.40.2",
                    "sample_fmt": "fltp",
                    "sample_rate": "48000",
                    "channels": 1,
                    "channel_layout": "mono",
                    "bits_per_sample": 0,
                    "initial_padding": 0,
                    "id": "0x2",
                    "r_frame_rate": "0/0",
                    "avg_frame_rate": "0/0",
                    "time_base": "1/48000",
                    "start_pts": 0,
                    "start_time": "0.000000",
                    "duration_ts": 96000,
                    "duration": "2.000000",
                    "bit_rate": "96890",
                    "nb_frames": "95",
                    "extradata_size": 5,
                    "disposition": {
                        "default": 1,
                        "dub": 0,
                        "original": 0,
                        "comment": 0,
                        "lyrics": 0,
                        "karaoke": 0,
                        "forced": 0,
                        "hearing_impaired": 0,
                        "visual_impaired": 0,
                        "clean_effects": 0,
                        "attached_pic": 0,
                        "timed_thumbnails": 0,
                        "non_diegetic": 0,
                        "captions": 0,
                        "descriptions": 0,
                        "metadata": 0,
                        "dependent": 0,
                        "still_image": 0,
                        "multilayer": 0
                    },
                    "tags": {
                        "language": "und",
                        "handler_name": "SoundHandler"
                    }
                }
            ],
            "format": {
                "filename": ".builds\\m3-samples\\sample8.mp4",
                "nb_streams": 2,
                "nb_programs": 0,
                "nb_stream_groups": 0,
                "format_name": "mov,mp4,m4a,3gp,3g2,mj2",
                "format_long_name": "QuickTime / MOV",
                "start_time": "0.000000",
                "duration": "2.000000",
                "size": "494122",
                "bit_rate": "1976488",
                "probe_score": 100,
                "tags": {
                    "major_brand": "isom",
                    "minor_version": "512",
                    "compatible_brands": "isomiso2avc1mp41",
                    "encoder": "Lavf62.12.101"
                }
            }
        }
        """;

    // ffprobe 8.1.1 of an HEVC Main 10 BT.2020 / PQ sample produced with libx265
    // (yuv420p10le; ffprobe reports no bits_per_raw_sample for this stream).
    public const string TenBitHdrMp4 = """
        {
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
                    "view_ids_available": "",
                    "view_pos_available": "",
                    "id": "0x1",
                    "r_frame_rate": "24000/1001",
                    "avg_frame_rate": "24000/1001",
                    "time_base": "1/24000",
                    "start_pts": 0,
                    "start_time": "0.000000",
                    "duration_ts": 48048,
                    "duration": "2.002000",
                    "bit_rate": "1560747",
                    "nb_frames": "48",
                    "extradata_size": 2455,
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
            "format": {
                "filename": ".builds\\m3-samples\\sample10bit.mp4",
                "nb_streams": 1,
                "nb_programs": 0,
                "nb_stream_groups": 0,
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

    // ffprobe 8.1.1 of sample8.mp4 remuxed with -display_rotation 90.
    public const string RotatedStreams = """
        {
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
                    ]
                }
            ],
            "format": {
                "format_name": "mov,mp4,m4a,3gp,3g2,mj2",
                "duration": "1.968633"
            }
        }
        """;

    public const string Unavailable = """
        {
            "streams": [
                {
                    "index": 0,
                    "codec_name": "mjpeg",
                    "codec_type": "video",
                    "width": 100,
                    "height": 100,
                    "pix_fmt": "yuvj420p",
                    "avg_frame_rate": "0/0",
                    "r_frame_rate": "0/0",
                    "duration": "N/A",
                    "bit_rate": "N/A"
                }
            ],
            "format": {
                "format_name": "image2",
                "format_long_name": "image2 sequence",
                "duration": "N/A",
                "size": "1234",
                "bit_rate": "N/A"
            }
        }
        """;

    // ffprobe with -show_error of a truncated MP4 whose header was still readable: exit 1, complete
    // format/streams document plus the error object. The probe must use the document instead of failing.
    public const string TruncatedMp4 = """
        {
            "programs": [],
            "streams": [
                {
                    "index": 0,
                    "codec_name": "mpeg4",
                    "codec_type": "video",
                    "width": 320,
                    "height": 200,
                    "pix_fmt": "yuv420p",
                    "r_frame_rate": "10/1",
                    "avg_frame_rate": "10/1",
                    "duration": "2.000000",
                    "bit_rate": "374744",
                    "nb_frames": "20",
                    "disposition": { "default": 1, "attached_pic": 0 }
                }
            ],
            "format": {
                "nb_streams": 1,
                "format_name": "mov,mp4,m4a,3gp,3g2,mj2",
                "format_long_name": "QuickTime / MOV",
                "duration": "2.000000",
                "size": "56800",
                "bit_rate": "227200"
            },
            "error": {
                "code": -1094995529,
                "string": "Invalid data found when processing input"
            }
        }
        """;

    // ffprobe with -show_error of an MP3: a valid document with no video stream at all.
    public const string AudioOnlyMp3 = """
        {
            "streams": [
                {
                    "index": 0,
                    "codec_name": "mp3",
                    "codec_long_name": "MP3 (MPEG audio layer 3)",
                    "codec_type": "audio",
                    "sample_fmt": "fltp",
                    "sample_rate": "44100",
                    "channels": 2,
                    "channel_layout": "stereo",
                    "duration": "3.000000",
                    "bit_rate": "128000"
                }
            ],
            "format": {
                "nb_streams": 1,
                "format_name": "mp3",
                "format_long_name": "MP3 (MPEG audio layer 3)",
                "duration": "3.000000",
                "size": "48000",
                "bit_rate": "128000"
            }
        }
        """;

    // ffprobe with -show_error of a subtitle file: a valid document with no video stream.
    public const string SubtitleSrt = """
        {
            "streams": [
                {
                    "index": 0,
                    "codec_name": "subrip",
                    "codec_long_name": "SubRip subtitle",
                    "codec_type": "subtitle"
                }
            ],
            "format": {
                "nb_streams": 1,
                "format_name": "srt",
                "format_long_name": "SubRip subtitle",
                "size": "120",
                "probe_score": 100
            }
        }
        """;
}
