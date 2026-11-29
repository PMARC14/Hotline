namespace Hotline.Core.Files;

public sealed class RealFileSystem : IFileSystem
{
    private const int UnableToMoveReplacementWithBackup = unchecked((int)0x80070499);

    // File.Exists/Directory.Exists hide access errors, which must not look like a missing config file.
    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    public bool FileExists(string path) => Attributes(path) is { } attributes && !attributes.HasFlag(FileAttributes.Directory);
    public bool DirectoryExists(string path) => Attributes(path) is { } attributes && attributes.HasFlag(FileAttributes.Directory);
    public byte[] ReadAllBytes(string path) => File.ReadAllBytes(path);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
    public void WriteDurable(string path, byte[] bytes) => DurableFile.WriteBytes(path, bytes);

    public bool WriteDurable(string path, byte[] bytes, string stagingDirectory, string? displacedPath, Func<bool> canPublish)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(stagingDirectory);
        var staged = DurableFile.StageBytes(Path.Combine(stagingDirectory, Path.GetFileName(path)), bytes);
        try
        {
            if (!canPublish()) return false;
            if (displacedPath is null)
            {
                try { File.Move(staged, path, overwrite: false); }
                catch (IOException) when (FileExists(path)) { return false; }
            }
            else
            {
                try { File.Replace(staged, path, displacedPath, ignoreMetadataErrors: true); }
                catch (IOException ex) when (ex.HResult == UnableToMoveReplacementWithBackup)
                {
                    // Windows moved the displaced file to the backup but could not publish the staged file.
                    try { File.Move(displacedPath, path, overwrite: false); }
                    catch (IOException) when (FileExists(path)) { }
                    return false;
                }
                catch (FileNotFoundException) when (!FileExists(path)) { return false; }
            }
            return true;
        }
        finally { DurableFile.DeleteTemporary(staged); }
    }

    public IEnumerable<string> EnumerateDirectories(string path) => Directory.EnumerateDirectories(path);
    public IEnumerable<string> EnumerateFiles(string path, string pattern) => Directory.EnumerateFiles(path, pattern);
    public void DeleteFile(string path) => File.Delete(path);
    public void DeleteDirectory(string path, bool recursive) => Directory.Delete(path, recursive);

    public void CopyFile(string source, string destination)
    {
        var created = false;
        try
        {
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created = true;
            input.CopyTo(output);
            output.Flush(flushToDisk: true);
        }
        catch
        {
            try { if (created) File.Delete(destination); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
