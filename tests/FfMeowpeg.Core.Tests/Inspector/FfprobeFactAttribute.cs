using FfMeowpeg.Core.Tests.Tooling;

namespace FfMeowpeg.Core.Tests.Inspector;

/// <summary>
/// A <see cref="FactAttribute"/> that skips at discovery time when no ffprobe is available.
/// xUnit.net 2.x has no runtime <c>Assert.Skip</c> (it only works in v3), so this is the
/// supported equivalent. The lookup itself is shared with the rest of the integration tests.
/// </summary>
internal sealed class FfprobeFactAttribute : FactAttribute
{
    public FfprobeFactAttribute()
    {
        if (TestToolLocator.FindFfprobe() is null)
        {
            Skip = TestToolLocator.MissingFfprobeSkip;
        }
    }
}
