namespace FfMeowpeg.Core.Output;

public interface IOutputFileSystem
{
    bool FileExists(string path);

    long GetFileLength(string path);

    bool DirectoryExists(string path);

    void CreateDirectory(string path);

    void Move(string sourcePath, string destinationPath, bool overwrite);

    void Copy(string sourcePath, string destinationPath, bool overwrite);

    void Delete(string path);
}

public sealed class PhysicalOutputFileSystem : IOutputFileSystem
{
    public bool FileExists(string path) => File.Exists(path);

    public long GetFileLength(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public void Move(string sourcePath, string destinationPath, bool overwrite) =>
        File.Move(sourcePath, destinationPath, overwrite);

    public void Copy(string sourcePath, string destinationPath, bool overwrite) =>
        File.Copy(sourcePath, destinationPath, overwrite);

    public void Delete(string path) => File.Delete(path);
}
