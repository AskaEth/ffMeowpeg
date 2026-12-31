namespace FfMeowpeg.Core.Contracts;

public sealed record JobDefinition(
    MediaKind MediaKind,
    string InputPath,
    string OutputPath,
    IReadOnlyList<string> Arguments,
    string? PresetName = null,
    int Priority = 0,
    TimeSpan? ExpectedDuration = null);
