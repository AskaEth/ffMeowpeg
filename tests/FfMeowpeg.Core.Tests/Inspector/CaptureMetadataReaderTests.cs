using FfMeowpeg.Core.Inspector;

namespace FfMeowpeg.Core.Tests.Inspector;

public sealed class CaptureMetadataReaderTests
{
    [Fact]
    public void FromTags_MapsPhoneCameraAudioAndImageLayouts()
    {
        var cases = new List<(string Name, string Json, string Path, CaptureMetadata Expected)>
        {
            (
                "手机视频",
                """
                {
                  "streams": [
                    {
                      "index": 0,
                      "codec_type": "video",
                      "codec_name": "hevc",
                      "width": 1920,
                      "height": 1080,
                      "tags": {
                        "handler_name": "Core Media Video",
                        "encoder": "Lavc60.31.102 hevc"
                      }
                    }
                  ],
                  "format": {
                    "format_name": "mov,mp4,m4a,3gp,3g2,mj2",
                    "tags": {
                      "com.apple.quicktime.make": "Apple",
                      "com.apple.quicktime.model": "iPhone 15 Pro",
                      "com.apple.quicktime.software": "17.5.1",
                      "creation_time": "2024-06-01T04:05:06.000000Z",
                      "encoder": "Lavf60.16.100"
                    }
                  }
                }
                """,
                "phone.mp4",
                new CaptureMetadata(
                    DeviceMake: "Apple",
                    DeviceModel: "iPhone 15 Pro",
                    CapturedAt: "2024-06-01T04:05:06.000000Z",
                    Software: "17.5.1",
                    ContainerEncoder: "Lavf60.16.100",
                    StreamEncoder: "Lavc60.31.102 hevc",
                    Handler: "Core Media Video")),
            (
                "相机视频",
                """
                {
                  "streams": [
                    {
                      "index": 0,
                      "codec_type": "video",
                      "codec_name": "h264",
                      "tags": {
                        "handler_name": "VideoHandler",
                        "encoder": "x264 core 164 r3095"
                      }
                    }
                  ],
                  "format": {
                    "format_name": "mov,mp4,m4a,3gp,3g2,mj2",
                    "tags": {
                      "make": "Sony",
                      "model": "ILCE-7M3",
                      "creation_time": "2023-05-01T04:34:56.000000Z",
                      "encoder": "Lavf60.16.100"
                    }
                  }
                }
                """,
                "camera.mp4",
                new CaptureMetadata(
                    DeviceMake: "Sony",
                    DeviceModel: "ILCE-7M3",
                    CapturedAt: "2023-05-01T04:34:56.000000Z",
                    ContainerEncoder: "Lavf60.16.100",
                    StreamEncoder: "x264 core 164 r3095",
                    Handler: "VideoHandler")),
            (
                "MP3",
                """
                {
                  "streams": [
                    { "index": 0, "codec_type": "audio", "codec_name": "mp3" }
                  ],
                  "format": {
                    "format_name": "mp3",
                    "tags": { "encoder": "LAME3.100", "title": "Song" }
                  }
                }
                """,
                "track.mp3",
                new CaptureMetadata(ContainerEncoder: "LAME3.100")),
            (
                "FLAC",
                """
                {
                  "streams": [
                    { "index": 0, "codec_type": "audio", "codec_name": "flac" }
                  ],
                  "format": {
                    "format_name": "flac",
                    "tags": {
                      "encoder": "Lavf60.31.102",
                      "vendor": "reference libFLAC 1.4.3 20230623"
                    }
                  }
                }
                """,
                "track.flac",
                new CaptureMetadata(
                    ContainerEncoder: "Lavf60.31.102",
                    Vendor: "reference libFLAC 1.4.3 20230623")),
            (
                "JPEG",
                """
                {
                  "streams": [
                    { "index": 0, "codec_type": "video", "codec_name": "mjpeg" }
                  ],
                  "format": {
                    "format_name": "image2",
                    "tags": { "encoder": "Lavf60.16.100" }
                  }
                }
                """,
                "photo.jpg",
                new CaptureMetadata(ContainerEncoder: "Lavf60.16.100")),
            (
                "PNG",
                """
                {
                  "streams": [
                    { "index": 0, "codec_type": "video", "codec_name": "png" }
                  ],
                  "format": { "format_name": "png_pipe" }
                }
                """,
                "image.png",
                new CaptureMetadata()),
        };

        foreach (var (name, json, path, expected) in cases)
        {
            var inspection = InspectionParser.Parse(json, path);
            var actual = CaptureMetadataReader.FromTags(inspection);

            Assert.True(
                expected == actual,
                $"{name}: expected {Describe(expected)}, actual {Describe(actual)}");
        }
    }

    [Fact]
    public void FromTags_CombinesQuickTimeAndSingleVideoCameraFieldsWithoutGuessingUnits()
    {
        var inspection = InspectionParser.Parse(
            """
            {
              "streams": [
                { "index": 0, "codec_type": "audio", "tags": { "ISO": "99", "model": "Recorder" } },
                { "index": 1, "codec_type": "video", "codec_name": "mjpeg", "disposition": { "attached_pic": 1 },
                  "tags": { "ISO": "100", "LensModel": "Cover lens" } },
                { "index": 2, "codec_type": "video", "codec_name": "hevc", "tags": {
                  "com.apple.quicktime.camera.lens_model": "Wide Camera",
                  "com.apple.quicktime.camera.focal_length.35mm_equivalent": "24",
                  "Exif.Photo.FocalLength": "6.86 mm",
                  "ISO_SPEED_RATINGS": " 320 ",
                  "f-number": "1.8",
                  "exposure_time": "1/60",
                  "ExposureBiasValue": "-1/3 EV"
                } }
              ],
              "format": { "format_name": "mov,mp4", "tags": {
                "com.apple.quicktime.make": "Apple", "com.apple.quicktime.model": "iPhone",
                "creation_time": "2025-01-01T00:00:00Z", "com.apple.quicktime.creationdate": "2024-12-30T10:00:00+0800",
                "com.apple.quicktime.location.ISO6709": "+31.23+121.47/", "iso": "N/A"
              } }
            }
            """,
            "video.mov");

        var capture = CaptureMetadataReader.FromTags(inspection);
        Assert.Equal("Apple", capture.DeviceMake);
        Assert.Equal("iPhone", capture.DeviceModel);
        Assert.Equal("Wide Camera", capture.Lens);
        Assert.Equal("320", capture.Iso);
        Assert.Equal("1.8", capture.Aperture);
        Assert.Equal("1/60", capture.ShutterSpeed);
        Assert.Equal("-1/3 EV", capture.ExposureBias);
        Assert.Equal("6.86 mm（35 mm 等效 24）", capture.FocalLength);
        Assert.Equal("2024-12-30T10:00:00+0800", capture.CapturedAt);
        Assert.Equal("+31.23+121.47/", capture.Location);
        Assert.True(CaptureMetadataReader.FromVideoTags(inspection.Streams[0]).IsEmpty);
        Assert.True(CaptureMetadataReader.FromVideoTags(inspection.Streams[1]).IsEmpty);
    }

    [Fact]
    public void FromTags_KeepsSeparateVideoSourcesSeparate()
    {
        var inspection = InspectionParser.Parse(
            """
            {
              "streams": [
                { "index": 0, "codec_type": "video", "tags": { "com.android.manufacturer": "A", "camera.lens_model": "Wide" } },
                { "index": 1, "codec_type": "video", "tags": { "CameraModel": "B", "ISO": "640", "Shutter Speed": "1/125 s" } }
              ],
              "format": { "format_name": "matroska" }
            }
            """,
            "sources.mkv");

        Assert.True(CaptureMetadataReader.FromTags(inspection).IsEmpty);
        Assert.Equal(new CaptureMetadata(DeviceMake: "A", Lens: "Wide"),
            CaptureMetadataReader.FromVideoTags(inspection.Streams[0]));
        Assert.Equal(new CaptureMetadata(DeviceModel: "B", Iso: "640", ShutterSpeed: "1/125 s"),
            CaptureMetadataReader.FromVideoTags(inspection.Streams[1]));
    }

    [Fact]
    public void FromTags_IgnoresConflictingCameraAndUnrelatedTagValues()
    {
        var inspection = InspectionParser.Parse(
            """
            {
              "streams": [{ "index": 0, "codec_type": "video", "tags": { "model": "B", "ISO": "800" } }],
              "format": { "tags": {
                "model": "A", "vendor.lens": "misc", "ApertureValue": "3", "ShutterSpeedValue": "5", "ISO": "unknown"
              } }
            }
            """,
            "remux.mov");

        Assert.Equal(new CaptureMetadata(DeviceModel: "A"), CaptureMetadataReader.FromTags(inspection));
        Assert.Equal("800", CaptureMetadataReader.FromVideoTags(inspection.Streams[0]).Iso);
    }

    [Fact]
    public void Read_PrefersExifAndKeepsEncoderRowsSeparate()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".jpg");
        try
        {
            var tiff = new TiffBuilder(littleEndian: true)
                .AddIfd0Ascii(0x010F, "ExifMake")
                .AddIfd0Ascii(0x0110, "ExifCam")
                .AddIfd0Ascii(0x0131, "ExifSoft 1.0")
                .AddExifRational(0x829D, 18, 10)
                .AddExifRational(0x829A, 1, 125)
                .AddExifShort(0x8827, 100)
                .AddExifAscii(0x9003, "2023:05:01 12:34:56")
                .Build();
            File.WriteAllBytes(path, ExifImageBytes.Jpeg(tiff));

            var inspection = InspectionParser.Parse(
                """
                {
                  "streams": [
                    {
                      "index": 0,
                      "codec_type": "video",
                      "codec_name": "mjpeg",
                      "tags": { "handler_name": "VideoHandler" }
                    }
                  ],
                  "format": {
                    "format_name": "image2",
                    "tags": {
                      "make": "TagMake",
                      "model": "TagCam",
                      "LensModel": "TagLens",
                      "iso": "2500",
                      "FNumber": "5.6",
                      "ExposureTime": "0.2",
                      "encoder": "Lavf60.16.100"
                    }
                  }
                }
                """,
                path);

            var capture = CaptureMetadataReader.Read(inspection);

            Assert.Equal("ExifMake", capture.DeviceMake);
            Assert.Equal("ExifCam", capture.DeviceModel);
            Assert.Equal("TagLens", capture.Lens);
            Assert.Equal("ExifSoft 1.0", capture.Software);
            Assert.Equal("2023-05-01 12:34:56", capture.CapturedAt);
            Assert.Equal("f/1.8", capture.Aperture);
            Assert.Equal("1/125 s", capture.ShutterSpeed);
            Assert.Equal("100", capture.Iso);
            Assert.Equal("Lavf60.16.100", capture.ContainerEncoder);
            Assert.Equal("VideoHandler", capture.Handler);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_IgnoresExifForNonImageExtensionsAndMissingFiles()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            var tiff = new TiffBuilder(littleEndian: true)
                .AddIfd0Ascii(0x010F, "ExifMake")
                .Build();
            File.WriteAllBytes(path, ExifImageBytes.Jpeg(tiff));

            var inspection = InspectionParser.Parse(
                """
                {
                  "format": {
                    "format_name": "mov,mp4,m4a,3gp,3g2,mj2",
                    "tags": { "make": "TagMake", "encoder": "Lavf60.16.100" }
                  }
                }
                """,
                path);

            var capture = CaptureMetadataReader.Read(inspection);
            Assert.Equal("TagMake", capture.DeviceMake);
        }
        finally
        {
            File.Delete(path);
        }

        var missing = InspectionParser.Parse(
            """{ "format": { "tags": { "encoder": "Lavf60.16.100" } } }""",
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".jpg"));
        Assert.Equal("Lavf60.16.100", CaptureMetadataReader.Read(missing).ContainerEncoder);
    }

    private static string Describe(CaptureMetadata capture) =>
        $"make={capture.DeviceMake}, model={capture.DeviceModel}, lens={capture.Lens}, "
        + $"iso={capture.Iso}, aperture={capture.Aperture}, shutter={capture.ShutterSpeed}, "
        + $"bias={capture.ExposureBias}, focal={capture.FocalLength}, captured={capture.CapturedAt}, "
        + $"location={capture.Location}, software={capture.Software}, "
        + $"container={capture.ContainerEncoder}, stream={capture.StreamEncoder}, handler={capture.Handler}, vendor={capture.Vendor}";
}
