using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Inspector;

namespace FfMeowpeg.Core.Tests.Inspector;

public sealed class AudioCoverReaderTests
{
    private static readonly InspectionStream Audio = new(0, MediaStreamKind.Audio, "flac");
    private static readonly InspectionStream Art = new(4, MediaStreamKind.Image, "png",
        DispositionFlags: ["attached_pic"]);

    private static FileInspection FileWith(params InspectionStream[] streams) =>
        InspectionParser.Parse("""{"format":{"size":"1024"}}""", "album.flac") with { Streams = streams };

    [Fact]
    public void SelectStream_PrefersFrontCoverUsingItsOriginalStreamIndex()
    {
        var inspection = InspectionParser.Parse("""
            {
              "format": { "size": "1024" },
              "streams": [
                { "index": 0, "codec_type": "audio", "codec_name": "flac" },
                { "index": 3, "codec_type": "video", "codec_name": "mjpeg",
                  "disposition": { "attached_pic": 1 }, "tags": { "comment": "Cover (back)" } },
                { "index": 7, "codec_type": "video", "codec_name": "png",
                  "disposition": { "attached_pic": 1 }, "tags": { "COMMENT": "Cover (front)" } }
              ]
            }
            """, "album.flac");

        Assert.Equal(7, AudioCoverReader.SelectStream(inspection));
    }

    [Fact]
    public void SelectStream_FallsBackToFirstUnlabeledPicture()
    {
        Assert.Equal(4, AudioCoverReader.SelectStream(FileWith(Audio, Art, Art with { Index = 5 })));
    }

    [Fact]
    public async Task ReadAsync_SkipsFilesWithoutEmbeddedAudioArtworkBeforeResolvingExecutable()
    {
        var reader = new AudioCoverReader(() => throw new Exception("Should not resolve FFmpeg"));
        Assert.Null(await reader.ReadAsync(FileWith(Audio)));
        Assert.Null(await reader.ReadAsync(FileWith(Art)));
        Assert.Null(await reader.ReadAsync(FileWith(Audio, Art with { DispositionFlags = null })));
        Assert.Null(await reader.ReadAsync(FileWith(Audio, new InspectionStream(1, MediaStreamKind.Video, "h264"), Art)));
    }

    [Fact]
    public async Task ReadAsync_ToleratesMissingToolButPropagatesCallerCancellation()
    {
        var reader = new AudioCoverReader(() => throw new FileNotFoundException());
        var inspection = FileWith(Audio, Art);
        Assert.Null(await reader.ReadAsync(inspection));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => reader.ReadAsync(inspection, new CancellationToken(canceled: true)));
    }
}
