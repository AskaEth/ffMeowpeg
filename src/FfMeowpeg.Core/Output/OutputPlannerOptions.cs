namespace FfMeowpeg.Core.Output;

/// <summary>
/// Options for <see cref="OutputPlanner"/>. Mirroring keeps the input folder layout under
/// the output directory by resolving each input path relative to <see cref="MirrorRoot"/>.
/// </summary>
public sealed record OutputPlannerOptions(
    bool MirrorSubdirectories = false,
    string? MirrorRoot = null);
