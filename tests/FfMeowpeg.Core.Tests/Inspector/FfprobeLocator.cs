using FfMeowpeg.Core.Tests.Tooling;

namespace FfMeowpeg.Core.Tests.Inspector;

/// <summary>
/// Locates a real ffprobe for the integration test through the shared <see cref="TestToolLocator"/>,
/// so it uses the same priority as the rest of the suite (configured path, repository tool drop,
/// then <c>PATH</c>).
/// </summary>
internal static class FfprobeLocator
{
    public static string? Find() => TestToolLocator.FindFfprobe();
}
