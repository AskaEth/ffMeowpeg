namespace FfMeowpeg.Core.Contracts;

public sealed record ColorInfo(string? Range, string? Space, string? Transfer, string? Primaries)
{
    public static ColorInfo Empty { get; } = new(null, null, null, null);
}
