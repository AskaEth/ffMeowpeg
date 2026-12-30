namespace FfMeowpeg.Core.Inspector;

public interface IFfprobeInspectionService
{
    Task<FileInspection> InspectAsync(string path, CancellationToken cancellationToken = default);
}
