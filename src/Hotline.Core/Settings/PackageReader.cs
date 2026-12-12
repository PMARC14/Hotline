using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Hotline.Core.Text.Localization;
using static Hotline.Core.Settings.SettingsPackage;

namespace Hotline.Core.Settings;

internal static class PackageReader
{
    // Deflate can't pass ~1000:1, so this only catches a squeezed run of one byte; the size limits do the real work.
    internal const int MaxRatio = 500, RatioFloor = 1024 * 1024;
    private const int MaxManifestBytes = 1024 * 1024;

    internal sealed record Loaded(PackageInfo Info, Dictionary<string, byte[]> Files);

    private static Loaded Refuse(string problem, int format = 0, string? version = null, DateTimeOffset? created = null) =>
        new(new PackageInfo(format, version, created, new Dictionary<SettingsCategory, int>(), [problem]), []);

    internal static Loaded Read(Stream input)
    {
        try
        {
            var stream = input;
            if (!input.CanSeek)
            {
                var copy = new MemoryStream();
                var buffer = new byte[81920];
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    copy.Write(buffer, 0, n);
                    if (copy.Length > MaxTotalBytes + MaxManifestBytes) return Refuse(Strings.Backup_Err_TooLarge);
                }
                copy.Position = 0;
                stream = copy;
            }
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            return Read(zip);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return Refuse(Strings.Backup_Err_NotZip);
        }
    }

    private static Loaded Read(ZipArchive zip)
    {
        var entries = zip.Entries;
        if (entries.Count > MaxEntries) return Refuse(L.F(Strings.Backup_Err_TooManyFiles, MaxEntries));

        // Structure first, before anything is decompressed: names, duplicates, declared sizes.
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ZipArchiveEntry? manifestEntry = null;
        var members = new List<(ZipArchiveEntry Entry, SettingsCategory Category)>();
        long declared = 0;
        foreach (var entry in entries)
        {
            var name = entry.FullName;
            if (!seen.Add(name)) { problems.Add(L.F(Strings.Backup_Err_Twice, LogName(name))); continue; }
            if (name == ManifestName) { manifestEntry = entry; continue; }
            if (PackageValidator.Classify(name) is not { } known) { problems.Add(L.F(Strings.Backup_Err_Unexpected, LogName(name))); continue; }
            if (entry.Length > MaxEntryBytes) { problems.Add(L.F(Strings.Backup_Err_EntryTooBig, LogName(name))); continue; }
            if (entry.Length > RatioFloor && entry.CompressedLength * MaxRatio < entry.Length)
                problems.Add(L.F(Strings.Backup_Err_Ratio, LogName(name)));
            declared += entry.Length;
            members.Add((entry, known.Category));
        }
        if (declared > MaxTotalBytes) problems.Add(Strings.Backup_Err_TotalTooBig);
        if (manifestEntry is null) problems.Add(Strings.Backup_Err_NoManifest);
        else if (manifestEntry.Length > MaxManifestBytes) problems.Add(Strings.Backup_Err_ManifestBig);
        if (problems.Count > 0) return Refuse(problems);

        var manifest = ParseManifest(manifestEntry!);
        if (manifest.Problem is not null) return Refuse(manifest.Problem, manifest.Format, manifest.AppVersion, manifest.Created);

        // The declared sizes can lie: read at most one byte more than declared and compare.
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<SettingsCategory, int>();
        long actual = 0;
        foreach (var (entry, category) in members)
        {
            using var s = entry.Open();
            var data = ReadBounded(s, entry.Length);
            if (data is null || data.Length != entry.Length) { problems.Add(L.F(Strings.Backup_Err_SizeLies, LogName(entry.FullName))); continue; }
            actual += data.Length;
            if (actual > MaxTotalBytes) { problems.Add(Strings.Backup_Err_TotalTooBig); break; }
            files[entry.FullName] = data;
            counts[category] = counts.GetValueOrDefault(category) + 1;
        }
        if (problems.Count == 0)
        {
            foreach (var path in manifest.Files.Keys.Where(p => !files.ContainsKey(p)))
                problems.Add(L.F(Strings.Backup_Err_Missing, LogName(path)));
            foreach (var (path, data) in files)
            {
                if (!manifest.Files.TryGetValue(path, out var listed)) problems.Add(L.F(Strings.Backup_Err_Unlisted, LogName(path)));
                else if (listed.Size != data.Length || !listed.Sha256.Equals(Convert.ToHexStringLower(SHA256.HashData(data)), StringComparison.OrdinalIgnoreCase))
                    problems.Add(L.F(Strings.Backup_Err_Mismatch, LogName(path)));
            }
        }
        if (problems.Count > 0) return Refuse(problems, manifest.Format, manifest.AppVersion, manifest.Created);
        return new Loaded(new PackageInfo(manifest.Format, manifest.AppVersion, manifest.Created, counts, []), files);
    }

    private static Loaded Refuse(List<string> problems, int format = 0, string? version = null, DateTimeOffset? created = null) =>
        new(new PackageInfo(format, version, created, new Dictionary<SettingsCategory, int>(), problems), []);

    private static byte[] ReadBounded(Stream s, long declared)
    {
        var limit = Math.Min(declared, MaxEntryBytes) + 1;
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        while (ms.Length < limit)
        {
            var n = s.Read(buffer, 0, (int)Math.Min(buffer.Length, limit - ms.Length));
            if (n <= 0) break;
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }

    private sealed record Manifest(int Format, string? AppVersion, DateTimeOffset? Created, Dictionary<string, (long Size, string Sha256)> Files, string? Problem);

    private static Manifest ParseManifest(ZipArchiveEntry entry)
    {
        var files = new Dictionary<string, (long, string)>(StringComparer.OrdinalIgnoreCase);
        Manifest Bad(string problem, int format = 0) => new(format, null, null, files, problem);
        try
        {
            using var stream = entry.Open();
            var data = ReadBounded(stream, MaxManifestBytes);
            if (data.Length > MaxManifestBytes) return Bad(Strings.Backup_Err_ManifestBig);
            if (data.Length != entry.Length) return Bad(L.F(Strings.Backup_Err_SizeLies, LogName(entry.FullName)));
            using var doc = JsonDocument.Parse(data, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var f) || !f.TryGetInt32(out var format) || format < 1)
                return Bad(Strings.Backup_Err_ManifestInvalid);
            if (format > CurrentFormat)
                return Bad(Strings.Backup_Err_Newer, format);

            var version = root.TryGetProperty("appVersion", out var v) && v.ValueKind == JsonValueKind.String ? LogName(v.GetString()) : null;
            DateTimeOffset? created = root.TryGetProperty("created", out var c) && c.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(c.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var when)
                ? when : null;
            if (!root.TryGetProperty("files", out var list) || list.ValueKind != JsonValueKind.Array)
                return Bad(Strings.Backup_Err_ListMissing);
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("path", out var p) || p.ValueKind != JsonValueKind.String
                    || !item.TryGetProperty("size", out var z) || !z.TryGetInt64(out var size)
                    || !item.TryGetProperty("sha256", out var h) || h.ValueKind != JsonValueKind.String
                    || !files.TryAdd(p.GetString()!, (size, h.GetString()!)))
                    return Bad(Strings.Backup_Err_ListInvalid, format);
            }
            return new Manifest(format, version, created, files, null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or InvalidOperationException)
        {
            return Bad(Strings.Backup_Err_ManifestUnreadable);
        }
    }
}
