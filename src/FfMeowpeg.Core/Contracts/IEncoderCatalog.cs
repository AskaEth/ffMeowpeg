namespace FfMeowpeg.Core.Contracts;

public sealed record EncoderInfo(
    string Name,
    string Description,
    MediaStreamKind Kind,
    bool IsHardwareAccelerated = false);

public sealed record EncoderCatalog(
    IReadOnlyList<EncoderInfo> Encoders,
    IReadOnlyList<string> Filters,
    IReadOnlyList<string> HardwareAccelerations);

public interface IEncoderCatalog
{
    Task<EncoderCatalog> GetCatalogAsync(bool refresh = false, CancellationToken cancellationToken = default);
}
