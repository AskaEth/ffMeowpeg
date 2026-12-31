using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Inspector;

namespace FfMeowpeg.Core.Tests.Inspector;

public sealed class InspectionParserTests
{
    [Fact]
    public void Parse_ExtractsTenBitHdrVideoFields()
    {
        var result = InspectionParser.Parse(InspectionSamples.TenBitHdrVideo, @"C:\media\sample10bit.mp4");

        Assert.Equal("mov,mp4,m4a,3gp,3g2,mj2", result.Format.FormatName);
        Assert.Equal("QuickTime / MOV", result.Format.FormatLongName);
        Assert.Equal(TimeSpan.FromSeconds(2.002), result.Format.Duration);
        Assert.Equal(394503, result.Format.SizeBytes!.Value);
        Assert.Equal(1576435, result.Format.BitRate!.Value);
        Assert.Equal(1, result.Format.StreamCount);
        Assert.Equal(1, result.VideoStreamCount);

        var video = Assert.Single(result.Streams);
        Assert.Equal(MediaStreamKind.Video, video.Kind);
        Assert.Equal("hevc", video.CodecName);
        Assert.Equal("Main 10", video.Profile);
        Assert.Equal(93, video.Level);
        Assert.Equal(1280, video.Width);
        Assert.Equal(720, video.Height);
        Assert.Equal(24000d / 1001, video.FrameRate!.Value, 6);
        Assert.Equal(10, video.BitDepth);
        Assert.Equal("yuv420p10le", video.PixelFormat);
        Assert.Equal("tv", video.ColorRange);
        Assert.Equal("bt2020nc", video.ColorSpace);
        Assert.Equal("smpte2084", video.ColorTransfer);
        Assert.Equal("bt2020", video.ColorPrimaries);
        Assert.True(video.IsHdr);
        Assert.Equal("PQ", video.HdrFormat);
        Assert.Equal("und", video.Language);
        Assert.Equal(new[] { "default" }, video.DispositionFlags!);
    }

    [Theory]
    [InlineData("bt2020-10")]
    [InlineData("bt2020-12")]
    [InlineData("linear")]
    [InlineData("smpte428")]
    [InlineData("smpte431")]
    [InlineData("smpte432")]
    [InlineData("unknown")]
    public void WideGamutAndMasteringDataAloneDoNotEstablishHdr(string transfer)
    {
        var stream = Assert.Single(InspectionParser.Parse(
            $$"""
            {
              "streams": [{
                "codec_type": "video", "color_primaries": "bt2020", "color_transfer": "{{transfer}}",
                "pix_fmt": "yuv420p10le",
                "side_data_list": [
                  { "side_data_type": "Mastering display metadata", "max_luminance": "10000000/10000" }
                ]
              }]
            }
            """, "wide.mp4").Streams);

        Assert.False(stream.IsHdr);
        Assert.Null(stream.HdrFormat);
        var fields = InspectionDisplay.HdrFields(stream);
        Assert.DoesNotContain("HDR", fields.Keys);
        Assert.Equal("1000 cd/m²", fields["母版最高亮度"]);
    }

    [Fact]
    public void HdrFields_ReadStreamSideDataAndRationalLuminance()
    {
        var streams = InspectionParser.Parse(
            """
            {
              "streams": [
                { "codec_type": "video", "color_transfer": "smpte2084", "side_data_list": [
                  { "side_data_type": "HDR10+ Dynamic Metadata (SMPTE 2094-40)" },
                  { "side_data_type": "Mastering display metadata", "min_luminance": "1/10000", "max_luminance": "40000000/10000" },
                  { "side_data_type": "Content light level metadata", "max_content": 1500, "max_average": 450 }
                ] },
                { "codec_type": "video", "codec_tag_string": "hvc1", "side_data_list": [
                  { "side_data_type": "DOVI configuration record", "dv_profile": 8, "dv_level": 6 }
                ] },
                { "codec_type": "video", "codec_tag_string": "dvh1" },
                { "codec_type": "video", "codec_tag_string": "dvhp" }
              ]
            }
            """, "video.mp4").Streams;

        var plus = InspectionDisplay.HdrFields(streams[0]);
        Assert.Equal("HDR10+", plus["HDR"]);
        Assert.Equal("0.0001 cd/m²", plus["母版最低亮度"]);
        Assert.Equal("4000 cd/m²", plus["母版最高亮度"]);
        Assert.Equal("1500 cd/m²", plus["MaxCLL"]);
        Assert.Equal("450 cd/m²", plus["MaxFALL"]);

        var dolby = InspectionDisplay.HdrFields(streams[1]);
        Assert.Equal("Dolby Vision", dolby["HDR"]);
        Assert.Equal("Profile 8", dolby["杜比视界档次"]);
        Assert.Equal("Level 6", dolby["杜比视界级别"]);
        Assert.Equal("Dolby Vision", streams[2].HdrFormat);
        Assert.False(streams[3].IsHdr);
    }

    [Fact]
    public void HdrFields_RecognizeHlgOnStillImageAndIgnoreInvalidLuminance()
    {
        var image = Assert.Single(InspectionParser.Parse(
            """
            {
              "streams": [{
                "codec_type": "video", "codec_name": "png", "color_transfer": "arib-std-b67",
                "side_data_list": [
                  { "side_data_type": "Mastering display metadata", "min_luminance": "1/0", "max_luminance": "NaN" },
                  { "side_data_type": "Content light level metadata", "max_content": -1, "max_average": 0 }
                ]
              }]
            }
            """, "still.png").Streams);

        Assert.Equal(MediaStreamKind.Image, image.Kind);
        Assert.True(image.IsHdr);
        Assert.Equal("HLG", Assert.Single(InspectionDisplay.HdrFields(image)).Value);
    }

    [Fact]
    public void Parse_ExtractsAudioFieldsAndLanguage()
    {
        var result = InspectionParser.Parse(InspectionSamples.AudioMka, "audio.mka");

        Assert.Equal("matroska,webm", result.Format.FormatName);
        Assert.Equal(TimeSpan.FromSeconds(2.023), result.Format.Duration);
        Assert.Equal(1, result.AudioStreamCount);
        Assert.True(result.Format.Tags!.ContainsKey("title"));

        var audio = Assert.Single(result.Streams);
        Assert.Equal(MediaStreamKind.Audio, audio.Kind);
        Assert.Equal("aac", audio.CodecName);
        Assert.Equal("LC", audio.Profile);
        Assert.Equal(44100, audio.SampleRate);
        Assert.Equal(1, audio.Channels);
        Assert.Equal("mono", audio.ChannelLayout);
        Assert.Equal("fltp", audio.SampleFormat);
        Assert.Equal(32, audio.BitDepth);
        Assert.Equal("jpn", audio.Language);
        Assert.Null(audio.DispositionFlags);
        Assert.False(audio.IsHdr);
    }

    [Fact]
    public void Parse_TreatsStillImageAsImageStream()
    {
        var result = InspectionParser.Parse(InspectionSamples.ImagePng, "image.png");

        Assert.Equal("png_pipe", result.Format.FormatName);
        Assert.Null(result.Format.Duration);
        Assert.Equal(684, result.Format.SizeBytes!.Value);
        Assert.Equal(0, result.VideoStreamCount);
        Assert.Equal(1, result.ImageStreamCount);
        Assert.True(result.IsStillImageFile);

        var image = Assert.Single(result.Streams);
        Assert.Equal(MediaStreamKind.Image, image.Kind);
        Assert.Equal("png", image.CodecName);
        Assert.Equal(320, image.Width);
        Assert.Equal(200, image.Height);
        Assert.Equal("rgb24", image.PixelFormat);
        Assert.Equal(8, image.BitDepth);
        Assert.Null(image.Level);
        Assert.Null(image.Duration);
        Assert.Null(image.BitRate);
    }

    [Fact]
    public void Parse_HandlesFormatOnlySubtitleDocument()
    {
        var result = InspectionParser.Parse(InspectionSamples.SubtitleSrt, "sub.srt");

        Assert.Equal("srt", result.Format.FormatName);
        Assert.Equal(1, result.Format.StreamCount);
        Assert.Equal(1, result.SubtitleStreamCount);
        Assert.Empty(result.Chapters);
        Assert.Empty(result.Programs);

        var subtitle = Assert.Single(result.Streams);
        Assert.Equal(MediaStreamKind.Subtitle, subtitle.Kind);
        Assert.Equal("subrip", subtitle.CodecName);
        Assert.Null(subtitle.Duration);
        Assert.Null(subtitle.BitDepth);
    }

    [Fact]
    public void Parse_ReadsChaptersAndStreamDetails()
    {
        var result = InspectionParser.Parse(InspectionSamples.ChaptersMkv, "chapters.mkv");

        Assert.Equal(2, result.ChapterCount);
        var first = result.Chapters[0];
        Assert.Equal(1, first.Id);
        Assert.Equal(TimeSpan.Zero, first.Start!.Value);
        Assert.Equal(TimeSpan.FromSeconds(1), first.End!.Value);
        Assert.Equal("Intro", first.Title);
        Assert.Equal("Body", result.Chapters[1].Title);

        Assert.Equal(2, result.Streams.Count);
        Assert.Equal(13, result.Streams[0].Level);
        Assert.Equal(320, result.Streams[0].Width);
        Assert.Equal("jpn", result.Streams[1].Language);
    }

    [Fact]
    public void Parse_ReadsRotationFromSideData()
    {
        var result = InspectionParser.Parse(InspectionSamples.RotatedVideo, "rotated.mp4");

        var video = Assert.Single(result.Streams);
        Assert.Equal(90, video.Rotation);
        var sideData = Assert.Single(video.SideData!);
        Assert.Equal("Display Matrix", sideData.Type);
        Assert.True(sideData.Properties.ContainsKey("rotation"));
    }

    [Fact]
    public void Parse_KeepsRawJsonAndBuildsTree()
    {
        var result = InspectionParser.Parse(InspectionSamples.TenBitHdrVideo, "sample10bit.mp4");

        Assert.Equal(InspectionSamples.TenBitHdrVideo, result.RawJson);
        var tree = result.BuildJsonTree();
        Assert.False(tree.IsTruncated);
        Assert.Equal(JsonTreeBuilder.DefaultNodeLimit, tree.NodeLimit);
        Assert.True(tree.NodeCount > 20);

        var root = tree.Root;
        Assert.Equal("$", root.Name);
        Assert.Null(root.Value);
        var streamsNode = Assert.Single(root.Children, node => node.Name == "streams");
        var streamNode = Assert.Single(streamsNode.Children);
        Assert.Equal("[0]", streamNode.Name);
        Assert.Contains(streamNode.Children, child => child.Name == "codec_name" && child.Value == "hevc");
        Assert.Contains(streamNode.Children, child => child.Name == "width" && child.Value == "1280");
    }

    [Fact]
    public void Parse_TruncatesTreeAtNodeLimit()
    {
        var result = InspectionParser.Parse(InspectionSamples.TenBitHdrVideo, "sample10bit.mp4");

        var tree = result.BuildJsonTree(treeNodeLimit: 5);

        Assert.True(tree.IsTruncated);
        Assert.Equal(5, tree.NodeCount);
        Assert.NotNull(tree.Root);
    }

    [Fact]
    public void Parse_FlattensMultilineSideDataValuesInTree()
    {
        var result = InspectionParser.Parse(InspectionSamples.RotatedVideo, "rotated.mp4");

        var tree = result.BuildJsonTree();
        var displayMatrix = FindNode(tree.Root, node => node.Name == "displaymatrix");
        Assert.NotNull(displayMatrix);
        Assert.DoesNotContain("\n", displayMatrix!.Value!, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", displayMatrix!.Value!, StringComparison.Ordinal);
        Assert.True(displayMatrix.Value!.Length <= 201);
    }

    [Fact]
    public void Parse_SurfacesFfprobeErrorDocumentWithoutThrowing()
    {
        const string missingFile =
            """{ "error": { "code": -2, "string": "No such file or directory" } }""";

        var result = InspectionParser.Parse(missingFile, "missing-file.mp4");

        Assert.Empty(result.Streams);
        Assert.Null(result.Format.FormatName);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Contains("-2", diagnostic);
        Assert.Contains("No such file or directory", diagnostic);
        Assert.Equal("$", result.BuildJsonTree().Root.Name);
    }

    [Fact]
    public void Parse_AcceptsEmptyObjectForUnknownFormat()
    {
        var result = InspectionParser.Parse("{}", "mystery.bin");

        Assert.Null(result.Format.FormatName);
        Assert.Equal(0, result.Format.StreamCount);
        Assert.Null(result.Format.Duration);
        Assert.Null(result.Format.Tags);
        Assert.Empty(result.Streams);
        Assert.Empty(result.Diagnostics);
        Assert.False(result.BuildJsonTree().Root.HasChildren);
    }

    [Fact]
    public void Parse_RejectsEmptyJson()
    {
        Assert.Throws<ArgumentException>(() => InspectionParser.Parse("  ", "clip.mp4"));
    }

    [Fact]
    public void Parse_RejectsNonObjectRoot()
    {
        Assert.Throws<FormatException>(() => InspectionParser.Parse("[]", "clip.mp4"));
    }

    private static JsonTreeNode? FindNode(JsonTreeNode node, Func<JsonTreeNode, bool> predicate)
    {
        if (predicate(node))
        {
            return node;
        }

        foreach (var child in node.Children)
        {
            if (FindNode(child, predicate) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
