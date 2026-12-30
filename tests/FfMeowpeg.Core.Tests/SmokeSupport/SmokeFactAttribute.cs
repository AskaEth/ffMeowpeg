using FfMeowpeg.Core.Video;

namespace FfMeowpeg.Core.Tests.SmokeSupport;

/// <summary>Hardware encoder a smoke case needs. An encoder that cannot run here turns the case into a skip.</summary>
public enum SmokeRequirement
{
    None,
    NvencHevc,
    AmfHevc,
}

/// <summary>
/// A <see cref="FactAttribute"/> that skips at discovery time when no ffmpeg/ffprobe is available, or when
/// the case needs a hardware encoder that the one-frame trial encode rejected.
/// </summary>
/// <remarks>
/// xUnit.net 2.x has no runtime <c>Assert.Skip</c>, so the only way to report a hardware-dependent case as
/// skipped instead of failed is to decide in the attribute constructor, which runs at discovery.
/// </remarks>
public sealed class SmokeFactAttribute : FactAttribute
{
    public SmokeFactAttribute(SmokeRequirement requirement = SmokeRequirement.None)
    {
        if (SmokeSkip.Reason(requirement) is { } skip)
        {
            Skip = skip;
        }
    }
}

/// <summary>The <see cref="TheoryAttribute"/> counterpart of <see cref="SmokeFactAttribute"/>.</summary>
public sealed class SmokeTheoryAttribute : TheoryAttribute
{
    public SmokeTheoryAttribute()
    {
        if (SmokeSkip.Reason(SmokeRequirement.None) is { } skip)
        {
            Skip = skip;
        }
    }
}

/// <summary>Name of the collection that serialises the smoke suite.</summary>
public static class SmokeCollection
{
    public const string Name = "ffmpeg-smoke";
}

/// <summary>
/// Runs the whole smoke suite in one collection with parallelisation disabled: the cases all drive one
/// ffmpeg install with real encodes, and running them side by side would skew the reported timings and
/// fight over hardware encoder sessions.
/// </summary>
[CollectionDefinition(SmokeCollection.Name, DisableParallelization = true)]
public sealed class FfmpegSmokeCollectionDefinition
{
}

internal static class SmokeSkip
{
    public static string? Reason(SmokeRequirement requirement)
    {
        if (SmokeTools.Find() is null)
        {
            return SmokeTools.MissingToolchainSkip;
        }

        if (requirement == SmokeRequirement.None)
        {
            return null;
        }

        var encoder = requirement switch
        {
            SmokeRequirement.NvencHevc => VideoEncoder.NvencHevc,
            SmokeRequirement.AmfHevc => VideoEncoder.AmfHevc,
            _ => throw new ArgumentOutOfRangeException(nameof(requirement), requirement, "Unknown smoke requirement."),
        };

        var verdict = SmokeTools.ProbeHardware(encoder);
        if (verdict.IsAvailable)
        {
            return null;
        }

        return $"{VideoEncoders.Get(encoder).DisplayName} 不可用，按硬件依赖跳过：{verdict.Diagnostic}";
    }
}
