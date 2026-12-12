namespace Hotline.Core.Plugins;

public static class PluginSamples
{
    /// <summary>Copy only new ids. Files, folders and links already at the destination all count as occupied.</summary>
    public static IReadOnlyList<string> Plan(IEnumerable<string> samples, IEnumerable<string> existing) =>
        samples.Where(PluginCatalog.IsId).Except(existing, StringComparer.OrdinalIgnoreCase).ToArray();

    public static IReadOnlyList<string> Plan(string samplesDir, string pluginsDir)
    {
        var root = new DirectoryInfo(pluginsDir);
        CheckRoot(root);
        return Plan(PluginCatalog.Installed(samplesDir).Where(p => p.Manifest is not null).Select(p => p.Id),
            root.Exists ? root.EnumerateFileSystemInfos().Select(entry => entry.Name) : []);
    }

    /// <summary>Publish a complete folder at once. Directory.Move fails if a destination appeared after planning.</summary>
    public static void Install(string samplesDir, string pluginsDir, string id)
    {
        if (!PluginCatalog.IsId(id)) throw new ArgumentException(nameof(id));
        var root = Directory.CreateDirectory(pluginsDir);
        CheckRoot(root);
        if (new DirectoryInfo(Path.Combine(samplesDir, id)).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(Text.Localization.Strings.Plugin_FolderLink);
        // Stage beside the destination so the rename also works when the user data lives on another volume.
        var staged = Path.Combine(root.FullName, ".sample-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staged);
        try
        {
            CopyDirectory(Path.Combine(samplesDir, id), staged);
            Directory.Move(staged, Path.Combine(root.FullName, id));
        }
        finally { if (Directory.Exists(staged)) Directory.Delete(staged, recursive: true); }
    }

    private static void CheckRoot(DirectoryInfo root)
    {
        if (root.Exists && root.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(Text.Localization.Strings.Plugin_FolderLink);
    }

    private static void CopyDirectory(string source, string target)
    {
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException(Text.Localization.Strings.Plugin_FolderLink);
            var destination = Path.Combine(target, entry.Name);
            if (entry is DirectoryInfo)
            {
                Directory.CreateDirectory(destination);
                CopyDirectory(entry.FullName, destination);
            }
            else File.Copy(entry.FullName, destination);
        }
    }
}
