using FfMeowpeg.Core.Output;

namespace FfMeowpeg.Core.Tests.Output;

internal sealed class FakeOutputFileSystem : IOutputFileSystem
{
    private readonly Dictionary<string, long> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);

    public bool SimulateCrossVolume { get; set; }

    public bool SimulateCopyFailure { get; set; }

    public bool SimulateStagingMoveFailure { get; set; }

    public List<(string Source, string Destination)> Moves { get; } = [];

    public List<(string Source, string Destination)> Copies { get; } = [];

    public List<string> Deletes { get; } = [];

    public List<string> CreatedDirectories { get; } = [];

    public void AddFile(string path, long length = 1024) => _files[path] = length;

    public bool FileExists(string path) => _files.ContainsKey(path);

    public long GetFileLength(string path) => _files.TryGetValue(path, out var length) ? length : 0;

    public bool DirectoryExists(string path) => _directories.Contains(path);

    public void CreateDirectory(string path)
    {
        _directories.Add(path);
        CreatedDirectories.Add(path);
    }

    public void Move(string sourcePath, string destinationPath, bool overwrite)
    {
        // Only the first hop (the completed temporary file, e.g. "clip.part.mp4") crosses
        // volumes; the staging file ("clip.mp4.part.tmp") is written on the destination volume.
        var isStaging = sourcePath.EndsWith(".part.tmp", StringComparison.OrdinalIgnoreCase);
        if (SimulateCrossVolume && !isStaging)
        {
            throw new IOException("Cross-device link not permitted.");
        }

        if (SimulateStagingMoveFailure && isStaging)
        {
            throw new IOException("Simulated staging move failure.");
        }

        if (!_files.ContainsKey(sourcePath))
        {
            throw new FileNotFoundException("Source file missing.", sourcePath);
        }

        if (_files.ContainsKey(destinationPath) && !overwrite)
        {
            throw new IOException($"Destination already exists: {destinationPath}");
        }

        var length = _files[sourcePath];
        _files.Remove(sourcePath);
        _files[destinationPath] = length;
        Moves.Add((sourcePath, destinationPath));
    }

    public void Copy(string sourcePath, string destinationPath, bool overwrite)
    {
        if (!_files.ContainsKey(sourcePath))
        {
            throw new FileNotFoundException("Source file missing.", sourcePath);
        }

        if (_files.ContainsKey(destinationPath) && !overwrite)
        {
            throw new IOException($"Destination already exists: {destinationPath}");
        }

        _files[destinationPath] = 0;
        Copies.Add((sourcePath, destinationPath));

        if (SimulateCopyFailure)
        {
            throw new IOException("Simulated copy failure.");
        }

        _files[destinationPath] = _files[sourcePath];
    }

    public void Delete(string path)
    {
        _files.Remove(path);
        Deletes.Add(path);
    }
}
