using System.ComponentModel;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Execution;

namespace FfMeowpeg.Core.Inspector;

/// <summary>Extracts one small PNG from an audio file's embedded artwork on demand.</summary>
public sealed class AudioCoverReader(Func<string> resolveExecutable)
{
    private const int ByteLimit = 512 * 1024;
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private readonly Func<string> _resolveExecutable = resolveExecutable
        ?? throw new ArgumentNullException(nameof(resolveExecutable));

    public static int? SelectStream(FileInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        if (inspection.AudioStreamCount == 0 || inspection.VideoStreamCount != 0)
        {
            return null;
        }

        int? first = null;
        foreach (var stream in inspection.Streams)
        {
            if (stream.Kind != MediaStreamKind.Image || stream.Index < 0
                || stream.DispositionFlags?.Contains("attached_pic") != true)
            {
                continue;
            }

            // FFmpeg exposes the FLAC/ID3 picture type as a comment such as "Cover (front)".
            if (IsFront(stream.Tags?.GetValueOrDefault("comment"))
                || IsFront(stream.Tags?.GetValueOrDefault("title")))
            {
                return stream.Index;
            }

            first ??= stream.Index;
        }

        return first;
    }

    private static bool IsFront(string? value) =>
        value?.Contains("front", StringComparison.OrdinalIgnoreCase) == true;

    public async Task<byte[]?> ReadAsync(FileInspection inspection, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (SelectStream(inspection) is not { } index)
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var request = new ProcessRunRequest(_resolveExecutable(), [
                "-nostdin", "-v", "error", "-protocol_whitelist", "file",
                "-max_pixels", "67108864", "-threads:v", "1", "-i", inspection.Path,
                "-map", FormattableString.Invariant($"0:{index}"), "-frames:v", "1",
                "-vf", "scale='min(256,iw)':'min(256,ih)':force_original_aspect_ratio=decrease",
                "-map_metadata", "-1", "-c:v", "png", "-pix_fmt", "rgba", "-threads:v", "1",
                "-f", "image2pipe", "pipe:1",
            ]);
            var bytes = await ProcessRunner.ReadBinaryOutputAsync(request, ByteLimit, timeout.Token)
                .ConfigureAwait(false);
            return bytes is { Length: > 24 } && bytes.AsSpan().StartsWith(PngSignature)
                ? bytes : null;
        }
        catch (Exception exception) when (exception is OperationCanceledException or Win32Exception
            or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // An unavailable decoder or a timeout must not turn an otherwise valid inspection into a failure.
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }
}
