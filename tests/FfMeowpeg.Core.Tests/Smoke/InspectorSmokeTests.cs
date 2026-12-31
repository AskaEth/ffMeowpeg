using System.Buffers.Binary;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Inspector;
using FfMeowpeg.Core.Tests.SmokeSupport;
using Xunit.Abstractions;

namespace FfMeowpeg.Core.Tests.Smoke;

[Collection(SmokeCollection.Name)]
public sealed class InspectorSmokeTests(ITestOutputHelper output) : SmokeTestBase(output)
{
    [SmokeTheory]
    [InlineData("flac", "flac", "copy")]
    [InlineData("mp3", "libmp3lame", "mjpeg")]
    [InlineData("m4a", "aac", "mjpeg")]
    public async Task Inspect_ReadsEmbeddedArtworkAsScaledPng(string extension, string audio, string picture)
    {
        var file = WorkspacePath($"内嵌 封面.{extension}");
        RunFfmpegOk("embed-cover", [
            "-v", "error", "-f", "lavfi", "-i", "anullsrc=r=48000:d=0.3", "-i", Sources.StillPng(),
            "-map", "0:a:0", "-map", "1:v:0", "-c:a", audio, "-c:v", picture,
            "-disposition:v:0", "attached_pic", "-metadata:s:v:0", "comment=Cover (front)", file,
        ]);

        var inspector = new FfprobeInspectionService(SmokeTools.Runner, Tools.FfprobePath);
        var inspection = await inspector.InspectAsync(file);
        var png = await new AudioCoverReader(() => Tools.FfmpegPath).ReadAsync(inspection);

        Assert.NotNull(png);
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, png[..8]);
        Assert.Equal(256, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(192, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
    }

    [SmokeFact]
    public async Task Inspect_SeparatesVideoAudioAndContainerEncoders()
    {
        var file = WorkspacePath("多轨.mkv");
        RunFfmpegOk("encode", [
            "-v", "error", "-f", "lavfi", "-i", "color=s=64x64:d=0.3",
            "-f", "lavfi", "-i", "anullsrc=r=48000:d=0.3",
            "-c:v", "libx264", "-c:a", "flac", file,
        ]);

        var inspector = new FfprobeInspectionService(SmokeTools.Runner, Tools.FfprobePath);
        var result = await inspector.InspectAsync(file);
        var video = Assert.Single(result.Streams, stream => stream.Kind == MediaStreamKind.Video);
        var audio = Assert.Single(result.Streams, stream => stream.Kind == MediaStreamKind.Audio);
        Assert.Contains("libx264", InspectionDisplay.EncoderForDisplay(video));
        Assert.Contains("flac", InspectionDisplay.EncoderForDisplay(audio));
        Assert.StartsWith("Lavf", CaptureMetadataReader.FromTags(result).ContainerEncoder);

        var still = await inspector.InspectAsync(Sources.StillPng());
        var image = Assert.Single(still.Streams);
        Assert.Equal(MediaStreamKind.Image, image.Kind);
        Assert.Equal("未记录", InspectionDisplay.EncoderForDisplay(image));
    }
}
