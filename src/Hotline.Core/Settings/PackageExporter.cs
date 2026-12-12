using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Hotline.Core.Tools;
using static Hotline.Core.Settings.SettingsPackage;

namespace Hotline.Core.Settings;

internal static class PackageExporter
{
    private sealed record Candidate(string Path, string FullPath, SettingsCategory Category);

    /// <summary>
    /// Writes the ticked categories of <paramref name="dataDirectory"/> to <paramref name="output"/> (a writable stream; left
    /// open). Files that couldn't be imported again (a name or size outside the limits, a link, an unreadable file) are left out
    /// and listed in the result.
    /// </summary>
    internal static ExportResult Export(string dataDirectory, IEnumerable<SettingsCategory> categories, Stream output,
        DateTimeOffset? now = null, string? appVersion = null)
    {
        var ticked = categories.Distinct().Order().ToList();
        var skipped = new List<SkippedFile>();
        var files = new List<(string Path, byte[] Data)>();
        long total = 0;
        foreach (var candidate in Candidates(dataDirectory, ticked, skipped))
        {
            if (files.Count >= MaxEntries - 1) { skipped.Add(new(candidate.Path, "too many files")); continue; }
            try
            {
                var info = new FileInfo(candidate.FullPath);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) { skipped.Add(new(candidate.Path, "a link, not a file")); continue; }
                if (info.Length > MaxEntryBytes) { skipped.Add(new(candidate.Path, "larger than 8 MB")); continue; }
                if (total + info.Length > MaxTotalBytes) { skipped.Add(new(candidate.Path, "the backup would pass 64 MB")); continue; }
                using var stream = new FileStream(candidate.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var data = new byte[checked((int)stream.Length)];
                stream.ReadExactly(data);
                total += data.Length;
                files.Add((candidate.Path, data));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped.Add(new(candidate.Path, "couldn't be read"));
            }
        }

        var stamp = now ?? DateTimeOffset.Now;
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, data) in files)
            {
                // Pictures and sounds are compressed already (and a stored entry keeps the import's ratio check out of the way).
                var level = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
                            || WouldTripRatioCheck(data)
                    ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                var entry = zip.CreateEntry(path, level);
                entry.LastWriteTime = stamp;
                using var stream = entry.Open();
                stream.Write(data);
            }
            var manifest = zip.CreateEntry(ManifestName, CompressionLevel.Optimal);
            manifest.LastWriteTime = stamp;
            using var m = manifest.Open();
            WriteManifest(m, ticked, files, stamp, appVersion ?? DefaultAppVersion());
        }
        var plaintext = new List<ExportEnvEntry>();
        foreach (var (_, data) in files.Where(f => f.Path == "mcp.json"))
        {
            try
            {
                foreach (var server in McpConfig.Parse(PackageValidator.DecodeUtf8(data)).Servers)
                    foreach (var (key, value) in server.Env)
                        if (!McpSecrets.TryParseToken(value, out _, out _)) plaintext.Add(new(server.Name, key));
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { }
        }
        return new ExportResult(files.Count, skipped) { PlaintextEnv = plaintext };
    }

    /// <summary>
    /// True when compressing <paramref name="data"/> would pass the ratio the reader refuses (see <see cref="PackageReader.MaxRatio"/>): a very
    /// repetitive text file. Such a file is stored uncompressed instead, so every file this writer produces can be imported again.
    /// </summary>
    private static bool WouldTripRatioCheck(byte[] data)
    {
        if (data.Length <= PackageReader.RatioFloor) return false;
        using var counter = new CountingStream();
        using (var deflate = new DeflateStream(counter, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(data);
        return counter.Count * (PackageReader.MaxRatio / 2) < data.Length; // a margin of two: the zip's own deflate may differ a little
    }

    private sealed class CountingStream : Stream
    {
        public long Count { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => Count;
        public override long Position { get => Count; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Count += count;
        public override void Write(ReadOnlySpan<byte> buffer) => Count += buffer.Length;
    }

    private static IEnumerable<Candidate> Candidates(string dataDirectory, List<SettingsCategory> ticked, List<SkippedFile> skipped)
    {
        foreach (var category in ticked)
        {
            var names = new List<string>();
            switch (category)
            {
                case SettingsCategory.Settings: names.Add("settings.json"); break;
                case SettingsCategory.Toolbar: names.Add("toolbar.json"); names.AddRange(Listing(dataDirectory, "icons", "*.png", skipped)); break;
                case SettingsCategory.Mcp: names.Add("mcp.json"); break;
                case SettingsCategory.Sounds: names.AddRange(Listing(dataDirectory, "sounds", "*.wav", skipped)); break;
                case SettingsCategory.Connections: names.AddRange(Listing(dataDirectory, "connections", "*.json", skipped)); break;
                case SettingsCategory.Actions: names.AddRange(Listing(dataDirectory, "actions", "*.md", skipped)); break;
                case SettingsCategory.Prompts: names.AddRange(Listing(dataDirectory, "prompts", "*.md", skipped)); break;
            }
            foreach (var name in names.Order(StringComparer.Ordinal))
            {
                var full = Path.Combine(dataDirectory, name.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full)) continue;
                // The same check an import makes: a name it would refuse (or one that isn't this category's) isn't exported.
                if (PackageValidator.Classify(name) is { } ok && ok.Category == category) yield return new Candidate(name, full, category);
                else skipped.Add(new(LogName(name), "not a name a backup can hold"));
            }
        }
    }

    /// <summary>The files of one folder as "folder/name" (the pattern also matches longer extensions on Windows; Classify sorts that out).</summary>
    private static IEnumerable<string> Listing(string dataDirectory, string folder, string pattern, List<SkippedFile> skipped)
    {
        try
        {
            var path = Path.Combine(dataDirectory, folder);
            return Directory.Exists(path)
                ? Directory.EnumerateFiles(path, pattern).Select(f => folder + "/" + Path.GetFileName(f)).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            skipped.Add(new(folder + "/", SkipReasons.FolderUnreadable)); // not silently: the user must know this part is missing
            return [];
        }
    }

    private static void WriteManifest(Stream stream, List<SettingsCategory> ticked, List<(string Path, byte[] Data)> files, DateTimeOffset created, string appVersion)
    {
        using var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        json.WriteStartObject();
        json.WriteNumber("format", CurrentFormat);
        json.WriteString("appVersion", appVersion);
        json.WriteString("created", created.ToString("o"));
        json.WriteStartArray("categories");
        foreach (var c in ticked) json.WriteStringValue(c.ToString().ToLowerInvariant());
        json.WriteEndArray();
        json.WriteStartArray("files");
        foreach (var (path, data) in files)
        {
            json.WriteStartObject();
            json.WriteString("path", path);
            json.WriteNumber("size", data.Length);
            json.WriteString("sha256", Convert.ToHexStringLower(SHA256.HashData(data)));
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static string DefaultAppVersion() =>
        typeof(SettingsPackage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown";
}
