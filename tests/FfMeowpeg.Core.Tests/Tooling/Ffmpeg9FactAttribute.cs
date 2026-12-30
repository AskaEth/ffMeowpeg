namespace FfMeowpeg.Core.Tests.Tooling;

/// <summary>
/// A <see cref="FactAttribute"/> for checks that only mean something on ffmpeg 9.x. When the located
/// build is missing or not 9.x the case is skipped at discovery with the version that was found, so a
/// machine with the 8.1.1 build on <c>PATH</c> cannot report a misleading green.
/// </summary>
public sealed class Ffmpeg9FactAttribute : FactAttribute
{
    public Ffmpeg9FactAttribute()
    {
        if (TestToolLocator.Find() is not { } tools)
        {
            Skip = TestToolLocator.MissingToolchainSkip;
            return;
        }

        if (!tools.IsFfmpeg9OrNewer)
        {
            Skip = $"需要 ffmpeg 9.x，当前 {tools.VersionLine}（{tools.FfmpegPath}）。";
        }
    }
}
