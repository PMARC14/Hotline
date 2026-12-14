using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text;
using Hotline.Core.Activation;
using Hotline.Core.Backends;
using Hotline.Core.Settings;
using Hotline.Core.Windowing;

namespace Hotline.Core.Tests.Settings;

public sealed class SettingsPackageTests : TempDirTest
{
    private static readonly byte[] Png16 = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAAVSURBVDhPY2AYXuA/GI2CUTAKyAEAeu0B/zEZFcQAAAAASUVORK5CYII=");

    private string _root => _dir;
    private string Data => Path.Combine(_root, "data");
    private string Target => Path.Combine(_root, "target");
    private string Backups => Path.Combine(Target, "backups");
    private readonly InMemorySecretStore _secrets = new();
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 15, 30, 5, TimeSpan.Zero);

    public SettingsPackageTests() => Directory.CreateDirectory(_root);

    // ---- fixtures ----------------------------------------------------------------------------

    private static string Wav(string marker = "") => "RIFF\0\0\0\0WAVEfmt " + marker;
    private static byte[] WavBytes(string marker = "") => Encoding.Latin1.GetBytes(Wav(marker));

    private static string Conn(string name, string type = "openAiCompatible") => $"{{\"version\":1,\"type\":\"{type}\",\"name\":\"{name}\"}}";

    private static void Put(string dir, string rel, string text) => PutBytes(dir, rel, Encoding.UTF8.GetBytes(text));

    private static void PutBytes(string dir, string rel, byte[] bytes)
    {
        var path = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>A data folder with something in every category, plus files that must never be exported.</summary>
    private void FillData(string dir)
    {
        Directory.CreateDirectory(dir);
        Put(dir, "settings.json", SettingsStore.Serialize(SettingsStore.Normalize(new HotlineSettings())));
        Put(dir, "toolbar.json", """{ "version": 3 }""");
        PutBytes(dir, "icons/my-btn.png", Png16);
        Put(dir, "mcp.json", """{ "version": 1, "mcpServers": {}, "approvals": {} }""");
        PutBytes(dir, "sounds/ding.wav", WavBytes());
        PutBytes(dir, "sounds/hotline.wav", WavBytes("b"));
        Put(dir, "connections/work.json", Conn("work"));
        Put(dir, "actions/fix.md", "Fix it.\n");
        Put(dir, "actions/shout.md", "SHOUT\n");
        Put(dir, "prompts/default.md", "You are Hotline.");
        // never exported
        Put(dir, "memory.md", "private notes");
        Put(dir, "history/chat1.json", "{}");
        Put(dir, "logs/hotline.log", "log");
        Put(dir, "backups/old/settings.json", "{}");
        Put(dir, ".defaults/settings.json", "{}");
        Put(dir, "settings.json.bak", "{}");
        Put(dir, "actions/fix.md.old", "old");
        Put(dir, "mcp.json.bak-20261022-153000", "{}");
        Put(dir, "sounds/readme.txt", "x");
    }

    private static MemoryStream Export(string dir, SettingsCategory[] categories, out ExportResult result)
    {
        var ms = new MemoryStream();
        result = SettingsPackage.Export(dir, categories, ms, Now, "1.2.3");
        ms.Position = 0;
        return ms;
    }

    private static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    /// <summary>A zip with the given entries and a correct manifest (unless told otherwise).</summary>
    private static MemoryStream Zip(IEnumerable<(string Name, byte[] Data)> entries, int format = 1, bool manifest = true,
        Func<string, string>? tamper = null, CompressionLevel level = CompressionLevel.Optimal)
    {
        var list = entries.ToList();
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in list)
            {
                var e = zip.CreateEntry(name, level);
                using var s = e.Open();
                s.Write(data);
            }
            if (manifest)
            {
                var files = list.Select(f => new { path = f.Name, size = f.Data.Length, sha256 = Sha(f.Data) });
                var json = JsonSerializer.Serialize(new
                {
                    format, appVersion = "1.2.3", created = Now.ToString("o"), categories = new[] { "settings" }, files,
                });
                if (tamper is not null) json = tamper(json);
                var m = zip.CreateEntry("hotline-export.json");
                using var s = m.Open();
                s.Write(Encoding.UTF8.GetBytes(json));
            }
        }
        ms.Position = 0;
        return ms;
    }

    private static (string, byte[]) E(string name, string text = "x") => (name, Encoding.UTF8.GetBytes(text));

    private ImportResult Import(Stream package, params SettingsCategory[] categories) =>
        SettingsPackage.Import(Target, package, categories.Length == 0 ? SettingsPackage.All : categories, Backups, _secrets, Now);

    private static IEnumerable<string> Relative(string dir) =>
        Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/'))
                .Where(f => f != "state.json").Order(StringComparer.Ordinal)
            : [];

    // ---- export ------------------------------------------------------------------------------

    [Fact]
    public void The_file_name_has_the_time()
    {
        Assert.Equal($"hotline-settings-{Now.ToLocalTime():yyyyMMdd-HHmm}.zip", SettingsPackage.FileName(Now));
    }

    [Fact]
    public void Every_category_has_a_localized_name()
    {
        foreach (var c in SettingsPackage.All) Assert.False(string.IsNullOrWhiteSpace(SettingsPackage.Name(c)));
        Assert.Equal(7, SettingsPackage.All.Count);
    }

    [Fact]
    public void Export_holds_the_ticked_categories_and_a_matching_manifest()
    {
        FillData(Data);
        using var zip = Export(Data, [.. SettingsPackage.All], out var result);

        using var archive = new ZipArchive(zip);
        var names = archive.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(
            ["actions/fix.md", "actions/shout.md", "connections/work.json", "hotline-export.json", "icons/my-btn.png", "mcp.json",
             "prompts/default.md", "settings.json", "sounds/ding.wav", "sounds/hotline.wav", "toolbar.json"], names);
        Assert.Equal(10, result.FileCount);

        using var doc = JsonDocument.Parse(archive.GetEntry("hotline-export.json")!.Open());
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("format").GetInt32());
        Assert.Equal("1.2.3", root.GetProperty("appVersion").GetString());
        Assert.Equal(Now, root.GetProperty("created").GetDateTimeOffset());
        Assert.Equal(7, root.GetProperty("categories").GetArrayLength());
        var files = root.GetProperty("files").EnumerateArray().ToList();
        Assert.Equal(10, files.Count);
        var fix = files.Single(f => f.GetProperty("path").GetString() == "actions/fix.md");
        Assert.Equal(Encoding.UTF8.GetByteCount("Fix it.\n"), fix.GetProperty("size").GetInt32());
        Assert.Equal(Sha(Encoding.UTF8.GetBytes("Fix it.\n")), fix.GetProperty("sha256").GetString());
    }

    [Theory]
    [InlineData(SettingsCategory.Settings, new[] { "settings.json" })]
    [InlineData(SettingsCategory.Toolbar, new[] { "icons/my-btn.png", "toolbar.json" })]
    [InlineData(SettingsCategory.Mcp, new[] { "mcp.json" })]
    [InlineData(SettingsCategory.Sounds, new[] { "sounds/ding.wav", "sounds/hotline.wav" })]
    [InlineData(SettingsCategory.Connections, new[] { "connections/work.json" })]
    [InlineData(SettingsCategory.Actions, new[] { "actions/fix.md", "actions/shout.md" })]
    [InlineData(SettingsCategory.Prompts, new[] { "prompts/default.md" })]
    public void Each_category_alone_exports_and_imports_only_its_files(SettingsCategory category, string[] expected)
    {
        FillData(Data);
        using var zip = Export(Data, [category], out var result);
        Assert.Equal(expected.Length, result.FileCount);
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true))
            Assert.Equal(expected, archive.Entries.Select(e => e.FullName).Where(n => n != "hotline-export.json").Order(StringComparer.Ordinal));

        zip.Position = 0;
        var info = SettingsPackage.Inspect(zip);
        Assert.True(info.IsValid, string.Join("; ", info.Problems));
        Assert.Equal([category], info.Counts.Keys);
        Assert.Equal(expected.Length, info.Counts[category]);

        zip.Position = 0;
        var imported = Import(zip);
        Assert.Null(imported.Error);
        Assert.Equal(expected, imported.Written.Order(StringComparer.Ordinal));
        Assert.Equal(expected, Relative(Target));
    }

    [Fact]
    public void Unticked_categories_are_absent()
    {
        FillData(Data);
        using var zip = Export(Data, [SettingsCategory.Actions, SettingsCategory.Mcp], out _);
        using var archive = new ZipArchive(zip);
        Assert.DoesNotContain(archive.Entries, e => e.FullName.StartsWith("sounds/") || e.FullName == "settings.json" || e.FullName.StartsWith("connections/"));
    }

    [Fact]
    public void Nothing_else_is_exported_even_when_everything_is_ticked()
    {
        FillData(Data);
        using var zip = Export(Data, [.. SettingsPackage.All], out _);
        using var archive = new ZipArchive(zip);
        foreach (var bad in new[] { "memory", "history", "logs", "backups", ".defaults", ".bak", ".old", "readme" })
            Assert.DoesNotContain(archive.Entries, e => e.FullName.Contains(bad, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Round_trip_into_a_fresh_folder_gives_identical_files()
    {
        FillData(Data);
        using var zip = Export(Data, [.. SettingsPackage.All], out _);
        var result = Import(zip);
        Assert.Null(result.Error);
        Assert.Empty(result.Skipped);
        Assert.Null(result.BackupFolder); // nothing existed to back up
        Assert.Equal(10, result.Written.Count);
        foreach (var rel in Relative(Target))
            Assert.Equal(File.ReadAllBytes(Path.Combine(Data, rel)), File.ReadAllBytes(Path.Combine(Target, rel)));
        Assert.Equal(10, Relative(Target).Count());
    }

    [Fact]
    public void Exporting_a_missing_data_folder_gives_an_empty_package()
    {
        using var zip = Export(Path.Combine(_root, "nope"), [.. SettingsPackage.All], out var result);
        Assert.Equal(0, result.FileCount);
        var info = SettingsPackage.Inspect(zip);
        Assert.True(info.IsValid);
        Assert.Empty(info.Counts);
    }

    [Fact]
    public void Export_skips_a_file_that_would_not_import_and_says_why()
    {
        FillData(Data);
        PutBytes(Data, "sounds/huge.wav", new byte[SettingsPackage.MaxEntryBytes + 1]);
        using var zip = Export(Data, [SettingsCategory.Sounds], out var result);
        Assert.Contains(result.Skipped, s => s.Path == "sounds/huge.wav");
        using var archive = new ZipArchive(zip);
        Assert.Null(archive.GetEntry("sounds/huge.wav"));
    }

    // ---- inspect -----------------------------------------------------------------------------

    [Theory]
    [InlineData(1024)]
    [InlineData(1024 * 1024 + 1)]
    public void A_stored_manifest_with_a_small_declared_size_and_large_actual_content_is_refused(int actualSize)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry(SettingsPackage.ManifestName, CompressionLevel.NoCompression);
            using var content = entry.Open();
            // The padding sits inside a string, so the first 32 bytes alone are not a valid manifest.
            const string head = "{\"format\":1,\"files\":[],\"pad\":\"";
            var json = Encoding.UTF8.GetBytes(head + new string('x', actualSize - head.Length - 2) + "\"}");
            Assert.Equal(actualSize, json.Length);
            content.Write(json);
        }
        var bytes = buffer.ToArray();
        // Stored data is read using the compressed length. Forge both uncompressed sizes while
        // retaining the actual compressed length and CRC, as an attacker-controlled ZIP can do.
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(22), 32);
        var central = bytes.AsSpan().IndexOf(new byte[] { 0x50, 0x4b, 0x01, 0x02 });
        Assert.True(central > 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(central + 24), 32);
        using var forged = new MemoryStream(bytes);
        using (var zip = new ZipArchive(forged, ZipArchiveMode.Read, leaveOpen: true))
        {
            var entry = Assert.Single(zip.Entries);
            Assert.Equal(32, entry.Length);
            using var actual = entry.Open();
            using var read = new MemoryStream();
            actual.CopyTo(read);
            // .NET 10.0.15 and older hand over the real content (Hotline must catch the lie); 10.0.16 and newer stop at
            // the declared size (Hotline then sees a cut-off manifest). Either way the package is refused below.
            Assert.True(read.Length == actualSize || read.Length == 32, $"read {read.Length} bytes");
        }
        forged.Position = 0;

        Assert.False(SettingsPackage.Inspect(forged).IsValid);
    }

    [Fact]
    public void Inspect_reports_version_date_and_counts()
    {
        FillData(Data);
        using var zip = Export(Data, [.. SettingsPackage.All], out _);
        var info = SettingsPackage.Inspect(zip);
        Assert.True(info.IsValid);
        Assert.Equal(1, info.Format);
        Assert.Equal("1.2.3", info.AppVersion);
        Assert.Equal(Now, info.Created);
        Assert.Equal(2, info.Counts[SettingsCategory.Toolbar]);
        Assert.Equal(2, info.Counts[SettingsCategory.Sounds]);
        Assert.Equal(1, info.Counts[SettingsCategory.Mcp]);
    }

    [Fact]
    public void A_file_that_is_not_a_zip_is_a_problem_not_an_exception()
    {
        var info = SettingsPackage.Inspect(new MemoryStream("not a zip"u8.ToArray()));
        Assert.False(info.IsValid);
        Assert.NotEmpty(info.Problems);
    }

    [Fact]
    public void A_zip_without_a_manifest_is_refused()
    {
        var info = SettingsPackage.Inspect(Zip([E("mcp.json", "{}")], manifest: false));
        Assert.False(info.IsValid);
    }

    [Fact]
    public void A_manifest_hash_that_does_not_match_is_refused_and_nothing_is_written()
    {
        var data = Encoding.UTF8.GetBytes("{}");
        using var zip = Zip([("mcp.json", data)], tamper: j => j.Replace(Sha(data), new string('0', 64)));
        Assert.False(SettingsPackage.Inspect(zip).IsValid);
        zip.Position = 0;
        var result = Import(zip);
        Assert.NotNull(result.Error);
        Assert.Empty(result.Written);
        Assert.Empty(Relative(Target));
    }

    [Fact]
    public void A_manifest_size_that_does_not_match_is_refused()
    {
        using var zip = Zip([E("mcp.json", "{}")], tamper: j => j.Replace("\"size\":2", "\"size\":3"));
        Assert.False(SettingsPackage.Inspect(zip).IsValid);
    }

    [Fact]
    public void A_file_the_manifest_does_not_list_is_refused()
    {
        using var zip = Zip([E("mcp.json", "{}"), E("actions/a.md", "x")], tamper: j => j.Replace("\"actions/a.md\"", "\"actions/b.md\""));
        Assert.False(SettingsPackage.Inspect(zip).IsValid);
    }

    [Fact]
    public void A_newer_format_is_refused_with_a_clear_message()
    {
        using var zip = Zip([E("mcp.json", "{}")], format: 2);
        var info = SettingsPackage.Inspect(zip);
        Assert.False(info.IsValid);
        Assert.Contains(info.Problems, p => p.Contains("newer", StringComparison.OrdinalIgnoreCase));
        zip.Position = 0;
        var result = Import(zip);
        Assert.Contains("newer", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Relative(Target));
    }

    // ---- zip-slip and name rules -------------------------------------------------------------

    [Theory]
    [InlineData("../x.md")]
    [InlineData("..\\x.md")]
    [InlineData("/abs/x.md")]
    [InlineData("\\abs\\x.md")]
    [InlineData("C:\\x.md")]
    [InlineData("C:/x.md")]
    [InlineData("a/../../b.md")]
    [InlineData("actions/../../b.md")]
    [InlineData("actions/../mcp.json")]
    [InlineData("./mcp.json")]
    [InlineData("actions/./fix.md")]
    [InlineData("connections/..%2f.json")]
    [InlineData("connections/..%2fx.json")]
    [InlineData("sounds/a.wav:stream")]
    [InlineData("sounds/a.wav::$DATA")]
    [InlineData("sounds/con.wav")]
    [InlineData("sounds/CON.wav")]
    [InlineData("sounds/nul.wav")]
    [InlineData("sounds/com1.wav")]
    [InlineData("actions/aux.md")]
    [InlineData("prompts/LPT3.md")]
    [InlineData("actions/fix.md/")]
    [InlineData("actions//fix.md")]
    [InlineData("actions\\fix.md")]
    [InlineData("actions/fix .md")]
    [InlineData("actions/fix.md ")]
    [InlineData("actions/fix.md.")]
    [InlineData("sounds/a..wav")]
    [InlineData("sounds/.wav")]
    [InlineData("icons/Not Valid.png")]
    [InlineData("icons/spacer.png")]
    [InlineData("icons/a_b.png")]
    [InlineData("icons/sub/a.png")]
    [InlineData("sounds/sub/a.wav")]
    [InlineData("connections/a b.json")]
    [InlineData("history/chat.json")]
    [InlineData("memory.md")]
    [InlineData("logs/hotline.log")]
    [InlineData(".defaults/settings.json")]
    [InlineData("backups/x/settings.json")]
    [InlineData("settings.json.bak")]
    [InlineData("toolbar.json.old")]
    [InlineData("Settings.json")]
    [InlineData("sub/settings.json")]
    [InlineData("actions/fix.txt")]
    [InlineData("sounds/a.mp3")]
    [InlineData("sounds/a\0.wav")]
    [InlineData("hotline-export.json.bak")]
    public void A_name_outside_the_allowed_shapes_refuses_the_whole_package(string name)
    {
        using var zip = Zip([E("mcp.json", "{}"), E(name)]);
        var info = SettingsPackage.Inspect(zip);
        Assert.False(info.IsValid, name);
        zip.Position = 0;
        var result = Import(zip);
        Assert.NotNull(result.Error);
        Assert.Empty(result.Written);
        Assert.Empty(Relative(Target));
        Assert.All(Relative(_root), f => Assert.StartsWith("target/", f)); // nothing escaped
    }

    [Fact]
    public void Names_the_project_uses_are_accepted()
    {
        using var zip = Zip([
            E("settings.json", "{}"), E("toolbar.json", "{}"), E("mcp.json", "{}"),
            ("icons/my-btn-2.png", Png16), ("sounds/Ding dong (2).wav", WavBytes()), ("sounds/a.b.wav", WavBytes()),
            E("connections/my-conn_1.json", Conn("my-conn_1")), E("actions/fix_it-2.md"), E("prompts/my prompt.md"),
        ]);
        var info = SettingsPackage.Inspect(zip);
        Assert.True(info.IsValid, string.Join("; ", info.Problems));
    }

    [Fact]
    public void Case_colliding_entries_are_refused()
    {
        using var zip = Zip([E("actions/Fix.md"), E("actions/fix.md")]);
        var info = SettingsPackage.Inspect(zip);
        Assert.False(info.IsValid);
        Assert.Contains(info.Problems, p => p.Contains("twice", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Duplicate_entries_are_refused()
    {
        using var zip = Zip([E("actions/fix.md", "a"), E("actions/fix.md", "b")]);
        Assert.False(SettingsPackage.Inspect(zip).IsValid);
    }

    // ---- limits ------------------------------------------------------------------------------

    [Fact]
    public void More_than_400_entries_are_refused()
    {
        using var zip = Zip(Enumerable.Range(0, 401).Select(i => E($"actions/a{i}.md")));
        var info = SettingsPackage.Inspect(zip);
        Assert.False(info.IsValid);
        Assert.Contains(info.Problems, p => p.Contains("400"));
    }

    [Fact]
    public void Exactly_400_files_are_fine()
    {
        using var zip = Zip(Enumerable.Range(0, 399).Select(i => E($"actions/a{i}.md")));
        Assert.True(SettingsPackage.Inspect(zip).IsValid); // 399 + the manifest
    }

    [Fact]
    public void An_entry_over_8_MB_is_refused()
    {
        var big = new byte[SettingsPackage.MaxEntryBytes + 1];
        Array.Fill(big, (byte)'a');
        using var zip = Zip([("prompts/big.md", big)], level: CompressionLevel.NoCompression);
        var info = SettingsPackage.Inspect(zip);
        Assert.False(info.IsValid);
        Assert.Contains(info.Problems, p => p.Contains("big.md"));
    }

    [Fact]
    public void More_than_64_MB_in_total_is_refused()
    {
        var chunk = new byte[7 * 1024 * 1024];
        new Random(1).NextBytes(chunk);
        for (var i = 0; i < chunk.Length; i++) chunk[i] = (byte)((chunk[i] % 90) + 32); // text, no NUL
        using var zip = Zip(Enumerable.Range(0, 10).Select(i => ($"prompts/p{i}.md", chunk)), level: CompressionLevel.NoCompression);
        var info = SettingsPackage.Inspect(zip);
        Assert.False(info.IsValid);
        Assert.Contains(info.Problems, p => p.Contains("64"));
    }

    [Fact]
    public void A_zip_bomb_ratio_is_refused()
    {
        var zeros = new byte[6 * 1024 * 1024]; // squeezes to a few KB
        using var zip = Zip([("prompts/bomb.md", zeros)]);
        Assert.True(zip.Length < 100_000);
        var info = SettingsPackage.Inspect(zip);
        Assert.False(info.IsValid);
        Assert.Contains(info.Problems, p => p.Contains("compress", StringComparison.OrdinalIgnoreCase));
    }

    // ---- content validation on import --------------------------------------------------------

    [Fact]
    public void Corrupt_content_is_skipped_with_a_reason_and_the_rest_is_written()
    {
        using var zip = Zip([
            E("settings.json", "{ not json"),
            E("toolbar.json", "{ not json"),
            E("mcp.json", "[1,2]"),
            ("icons/bad.png", "not a png"u8.ToArray()),
            ("sounds/bad.wav", "RIFFxxxxNOPE"u8.ToArray()),
            ("sounds/short.wav", "RIFF"u8.ToArray()),
            E("connections/c1.json", "{ nope"),
            E("actions/nul.md".Replace("nul", "withnul"), "a\0b"),
            E("prompts/nul.md".Replace("nul", "pn"), "a\0b"),
            E("actions/good.md", "Good."),
            ("sounds/good.wav", WavBytes()),
            ("icons/good.png", Png16),
            E("connections/good.json", Conn("good")),
        ]);
        var result = Import(zip);
        Assert.Null(result.Error);
        Assert.Equal(["actions/good.md", "connections/good.json", "icons/good.png", "sounds/good.wav"], result.Written.Order(StringComparer.Ordinal));
        Assert.Equal(9, result.Skipped.Count);
        Assert.All(result.Skipped, s => Assert.False(string.IsNullOrWhiteSpace(s.Reason)));
        Assert.Equal(["actions/good.md", "connections/good.json", "icons/good.png", "sounds/good.wav"], Relative(Target));
    }

    [Fact]
    public void A_toolbar_that_resolves_with_warnings_is_written_as_is()
    {
        const string odd = "{ \"version\": 3, \"buttons\": { \"x\": 7 }, \"mystery\": true, // comment\n}";
        using var zip = Zip([E("toolbar.json", odd)]);
        var result = Import(zip);
        Assert.Equal(["toolbar.json"], result.Written);
        Assert.Equal(odd, File.ReadAllText(Path.Combine(Target, "toolbar.json")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Import_skips_pictures_when_the_installed_toolbar_is_newer(bool packageHasToolbar)
    {
        const string newer = """{ "version": 4 }""";
        const string icon = "icons/my-btn.png";
        var entries = new List<(string, byte[])> { (icon, Png16), E("actions/fix.md", "Fix it.") };
        if (packageHasToolbar) entries.Add(E("toolbar.json", """{ "version": 3 }"""));
        using var zip = Zip(entries);
        var plan = SettingsPackage.PrepareImport(Target, zip, SettingsPackage.All, _secrets);
        Put(Target, "toolbar.json", newer);
        Put(Target, icon, "original picture bytes");

        var result = SettingsPackage.Import(plan, Backups, now: Now);

        Assert.Null(result.Error);
        Assert.Equal(["actions/fix.md"], result.Written);
        Assert.Equal(packageHasToolbar ? [icon, "toolbar.json"] : [icon], result.Skipped.Select(f => f.Path));
        Assert.All(result.Skipped, f => Assert.Equal("newer version left untouched", f.Reason));
        Assert.Equal(newer, File.ReadAllText(Path.Combine(Target, "toolbar.json")));
        Assert.Equal("original picture bytes", File.ReadAllText(Path.Combine(Target, icon)));
    }

    [Theory]
    [InlineData("id")]
    [InlineData("ID")]
    [InlineData("\\u0069d")]
    public void Imports_skip_connections_with_legacy_identity_fields(string property)
    {
        const string current = """{ "version": 1, "type": "local", "extension": { "id": "kept" } }""";
        using var zip = Zip([
            E("connections/imported.json", $$"""{ "version": 1, "type": "local", "{{property}}": "live" }"""),
            E("connections/current.json", current),
        ]);
        var result = Import(zip);
        Assert.Equal(["connections/current.json"], result.Written);
        Assert.Equal("connections/imported.json", Assert.Single(result.Skipped).Path);
        Assert.False(File.Exists(Path.Combine(Target, "connections", "imported.json")));
        Assert.Equal(current, File.ReadAllText(Path.Combine(Target, "connections", "current.json")));
    }

    // ---- backup and writing ------------------------------------------------------------------

    [Fact]
    public void Files_that_will_change_are_backed_up_with_the_same_relative_paths()
    {
        FillData(Data);
        using var zip = Export(Data, [SettingsCategory.Actions, SettingsCategory.Mcp, SettingsCategory.Sounds], out _);
        Put(Target, "actions/fix.md", "MY OWN FIX");
        Put(Target, "mcp.json", """{ "version": 1,"mcpServers":{"mine":{"command":"x"}}}""");
        Put(Target, "settings.json", "untouched");        // category not in the package
        Put(Target, "actions/unrelated.md", "keep me");   // not in the package
        Put(Target, "memory.md", "notes");

        var result = Import(zip);

        var backup = result.BackupFolder;
        Assert.NotNull(backup);
        Assert.Equal(Path.Combine(Backups, $"{Now.ToLocalTime():yyyyMMdd-HHmmss}-import"), backup);
        Assert.Equal(["actions/fix.md", "mcp.json"], Relative(backup!));
        Assert.Equal("MY OWN FIX", File.ReadAllText(Path.Combine(backup!, "actions", "fix.md")));
        Assert.Contains("mine", File.ReadAllText(Path.Combine(backup!, "mcp.json")));
        // the new content is in place, everything else is as it was
        Assert.Equal("Fix it.\n", File.ReadAllText(Path.Combine(Target, "actions", "fix.md")));
        Assert.Equal("untouched", File.ReadAllText(Path.Combine(Target, "settings.json")));
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(Target, "actions", "unrelated.md")));
        Assert.Equal("notes", File.ReadAllText(Path.Combine(Target, "memory.md")));
        Assert.True(File.Exists(Path.Combine(Target, "actions", "shout.md")));
        Assert.Equal(5, result.Written.Count);
    }

    [Fact]
    public void A_second_import_in_the_same_second_gets_its_own_backup_folder()
    {
        Put(Target, "actions/fix.md", "v0");
        using var first = Zip([E("actions/fix.md", "v1")]);
        var r1 = Import(first);
        using var second = Zip([E("actions/fix.md", "v2")]);
        var r2 = Import(second);
        Assert.NotEqual(r1.BackupFolder, r2.BackupFolder);
        Assert.Equal("v0", File.ReadAllText(Path.Combine(r1.BackupFolder!, "actions", "fix.md")));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(r2.BackupFolder!, "actions", "fix.md")));
    }

    [Fact]
    public void If_the_backup_fails_nothing_is_written()
    {
        Put(Target, "actions/fix.md", "mine");
        Directory.CreateDirectory(Target);
        File.WriteAllText(Backups, "a file where the backups folder should be");
        using var zip = Zip([E("actions/fix.md", "new"), E("actions/other.md", "o")]);
        var result = Import(zip);
        Assert.NotNull(result.Error);
        Assert.Empty(result.Written);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Target, "actions", "fix.md")));
        Assert.False(File.Exists(Path.Combine(Target, "actions", "other.md")));
    }

    [Fact]
    public void The_data_folder_is_created_when_missing()
    {
        Assert.False(Directory.Exists(Target));
        using var zip = Zip([E("actions/fix.md", "new")]);
        var result = Import(zip);
        Assert.Equal(["actions/fix.md"], result.Written);
        Assert.Equal("new", File.ReadAllText(Path.Combine(Target, "actions", "fix.md")));
    }

    [Fact]
    public void A_read_only_target_is_reported_and_the_other_files_still_go_in()
    {
        Put(Target, "actions/locked.md", "mine");
        File.SetAttributes(Path.Combine(Target, "actions", "locked.md"), FileAttributes.ReadOnly);
        using var zip = Zip([E("actions/locked.md", "new"), E("actions/free.md", "free")]);
        var result = Import(zip);
        Assert.Equal(["actions/free.md"], result.Written);
        Assert.Contains(result.Skipped, s => s.Path == "actions/locked.md");
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Target, "actions", "locked.md")));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(Target, "actions")).Length); // no temp file left behind
    }

    [Fact]
    public void Only_the_ticked_categories_are_imported()
    {
        FillData(Data);
        using var zip = Export(Data, [.. SettingsPackage.All], out _);
        var result = Import(zip, SettingsCategory.Sounds);
        Assert.Equal(["sounds/ding.wav", "sounds/hotline.wav"], result.Written.Order(StringComparer.Ordinal));
        Assert.Equal(["sounds/ding.wav", "sounds/hotline.wav"], Relative(Target));
    }

    [Fact]
    public void Connections_are_replaced_only_when_that_category_is_ticked()
    {
        Put(Target, "connections/work.json", Conn("work", "local"));
        FillData(Data);
        using var zip = Export(Data, [.. SettingsPackage.All], out _);
        Import(zip, SettingsCategory.Actions);
        Assert.Contains("local", File.ReadAllText(Path.Combine(Target, "connections", "work.json")));
        zip.Position = 0;
        // The connection changes type (and so where its saved key goes): the review asks, and confirming replaces it.
        var plan = SettingsPackage.PrepareImport(Target, zip, [SettingsCategory.Connections], _secrets);
        Assert.True(plan.RequiresExecutionConfirmation);
        SettingsPackage.Import(plan, Backups, executionConfirmed: true, Now);
        Assert.Contains("openAiCompatible", File.ReadAllText(Path.Combine(Target, "connections", "work.json")));
    }

    [Fact]
    public void Settings_that_turn_on_a_plugin_ask_before_importing()
    {
        Put(Data, "settings.json", """{ "version": 1, "plugins": { "enabled": ["usage-meter"] } }""");
        Put(Target, "plugins/usage-meter/plugin.json", """{ "version": 1, "name": "Usage", "command": "powershell.exe", "args": ["-File", "u.ps1"], "provides": ["meters"] }""");
        Put(Target, "plugins/usage-meter/powershell.exe", "");
        using var zip = Export(Data, [SettingsCategory.Settings], out _);
        var plan = SettingsPackage.PrepareImport(Target, zip, [SettingsCategory.Settings], _secrets);
        Assert.True(plan.RequiresExecutionConfirmation);
        var exe = Path.Combine(Target, "plugins", "usage-meter", "powershell.exe");
        Assert.Contains($"""usage-meter: "{exe}" -File u.ps1 [meters]""", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Null(SettingsPackage.Import(plan, Backups, executionConfirmed: true, Now).Error);
        Assert.Equal(["usage-meter"], new SettingsStore(Target).Load().Plugins.Enabled);
    }

    [Theory]
    [InlineData("other.exe", "one", "meters")]
    [InlineData("tool.exe", "two", "meters")]
    [InlineData("tool.exe", "one", "text")]
    public void Imported_enablement_rechecks_the_reviewed_manifest(string command, string arg, string capability)
    {
        Put(Data, "settings.json", """{"version":1,"plugins":{"enabled":["example"]}}""");
        Put(Target, "plugins/example/tool.exe", "");
        Put(Target, "plugins/example/other.exe", "");
        Put(Target, "plugins/example/plugin.json", """{"version":1,"command":"tool.exe","args":["one"],"provides":["meters"]}""");
        using var zip = Export(Data, [SettingsCategory.Settings], out _);
        var plan = SettingsPackage.PrepareImport(Target, zip, [SettingsCategory.Settings], _secrets);
        Put(Target, "plugins/example/plugin.json", $$"""{"version":1,"command":"{{command}}","args":["{{arg}}"],"provides":["{{capability}}"]}""");

        var result = SettingsPackage.Import(plan, Backups, executionConfirmed: true, Now);
        Assert.NotNull(result.Error);
        Assert.Empty(result.Written);
    }

    [Fact]
    public void A_local_executable_added_after_import_review_requires_a_new_confirmation()
    {
        Put(Data, "settings.json", """{"version":1,"plugins":{"enabled":["example"]}}""");
        var systemCommand = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        Assert.True(File.Exists(systemCommand));
        Put(Target, "plugins/example/plugin.json", """{"version":1,"command":"cmd.exe","provides":["meters"]}""");
        using var zip = Export(Data, [SettingsCategory.Settings], out _);
        var plan = SettingsPackage.PrepareImport(Target, zip, [SettingsCategory.Settings], _secrets);
        Put(Target, "plugins/example/cmd.exe", "");

        var result = SettingsPackage.Import(plan, Backups, executionConfirmed: true, Now);
        Assert.NotNull(result.Error);
        Assert.Empty(result.Written);
    }

    [Fact]
    public void Import_leaves_missing_and_invalid_plugins_disabled_even_if_installed_after_review()
    {
        Put(Data, "settings.json",
            """{"version":1,"Plugins":{"Enabled":["missing","broken","unresolved","available"],"futureFlag":true}}""");
        Put(Target, "plugins/broken/plugin.json", "{");
        Put(Target, "plugins/unresolved/plugin.json", """{"version":1,"command":"./missing.exe","provides":["text"]}""");
        Put(Target, "plugins/available/plugin.json", """{"version":1,"command":"local.exe","provides":["text"]}""");
        Put(Target, "plugins/available/local.exe", "");
        using var zip = Export(Data, [SettingsCategory.Settings], out _);
        var plan = SettingsPackage.PrepareImport(Target, zip, [SettingsCategory.Settings], _secrets);
        Put(Target, "plugins/missing/plugin.json", """{"version":1,"command":"local.exe","provides":["text"]}""");
        Put(Target, "plugins/missing/local.exe", "");

        var result = SettingsPackage.Import(plan, Backups, executionConfirmed: true, Now);
        Assert.Null(result.Error);
        Assert.Equal(["available"], new SettingsStore(Target).Load().Plugins.Enabled);
        Assert.Contains("futureFlag", File.ReadAllText(Path.Combine(Target, "settings.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void An_import_never_deletes()
    {
        Put(Target, "sounds/mine.wav", Wav());
        Put(Target, "connections/mine.json", Conn("mine"));
        using var zip = Zip([("sounds/theirs.wav", WavBytes())]);
        Import(zip);
        Assert.True(File.Exists(Path.Combine(Target, "sounds", "mine.wav")));
        Assert.True(File.Exists(Path.Combine(Target, "connections", "mine.json")));
    }

    // ---- connections that still need a key ---------------------------------------------------

    [Fact]
    public void Imported_connections_without_a_stored_key_are_listed()
    {
        using var zip = Zip([
            E("connections/gpt.json", Conn("gpt", "openAiCompatible")),
            E("connections/haskey.json", Conn("haskey", "anthropic")),
            E("connections/local.json", Conn("local", "local")),           // key optional
            E("connections/claude.json", Conn("claude", "claudeCode")),    // CLI
        ]);
        var plan = SettingsPackage.PrepareImport(Target, zip, SettingsPackage.All, _secrets);
        var result = SettingsPackage.Import(plan, Backups, executionConfirmed: true, Now);
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey("haskey"), "k");
        Assert.Equal(["gpt"], SettingsPackage.ConnectionsNeedingKey(Target, result, secrets));
    }

    // ---- compatibility: import, load, unrelated edit, export ----------------------------------

    private static JsonNode ExportedJson(ZipArchive zip, string path)
    {
        using var stream = zip.GetEntry(path)!.Open();
        return JsonNode.Parse(stream, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip })!;
    }

    [Fact]
    public void V1_scaled_widths_survive_a_diagnostics_edit()
    {
        const string original = """{"version": 1,"window":{"minWidth":600,"maxWidth":1000},"chat":{"memory":false}}""";
        using var incoming = Zip([E("settings.json", original)]);
        Assert.Equal(["settings.json"], Import(incoming).Written);
        var store = new SettingsStore(Target);
        var settings = store.Load();
        settings.Diagnostics.VerboseLogging = true; // unrelated to the old width units
        store.Save(settings);
        using var outgoing = Export(Target, [SettingsCategory.Settings], out _);
        using var archive = new ZipArchive(outgoing);
        var saved = ExportedJson(archive, "settings.json");
        Assert.Equal(600, (int)saved["window"]!["minWidth"]!);
        Assert.Equal(1000, (int)saved["window"]!["maxWidth"]!);
        Assert.Equal(1, (int)saved["version"]!);
        Assert.False((bool)saved["chat"]!["memory"]!);
        Assert.True((bool)saved["diagnostics"]!["verboseLogging"]!);
        Assert.Empty(SettingsTestFiles.Backups(Target, "settings.json")); // the imported bytes match lastWritten
    }

    private const string CompatToolbar = """
        {"version":3,"bottom":{"left":["quick","hello"],"right":[]},
         "buttons":{
           "quick":{"label":"Summarize","quickAction":"summarize","iconFile":"quick.png","shortcut":"Ctrl+Alt+1"},
           "hello":{"label":"Hello","text":"Hello!","send":true,"shortcut":"Ctrl+Alt+2"}}}
        """;

    [Fact]
    public void Mixed_case_toolbar_icons_import_export_and_load()
    {
        const string json = """{"version":3,"buttons":{"MiNe":{"text":"hi","iconFile":"mine.pNg"}}}""";
        using var incoming = Zip([E("toolbar.json", json), ("icons/MINE.PNG", Png16)]);
        var imported = Import(incoming);
        Assert.Equal(new[] { "icons/MINE.PNG", "toolbar.json" }, imported.Written.Order(StringComparer.Ordinal));
        var model = ToolbarFile.Load(Path.Combine(Target, "toolbar.json")).Model;
        Assert.Empty(model.Warnings);
        var button = Assert.Single(model.Buttons);
        Assert.Equal("MiNe", button.Id);
        Assert.Equal(Png16, CustomIcons.Read(CustomIcons.IconPath(CustomIcons.Folder(Target), button.IconFile)!).Bytes);
        using var outgoing = Export(Target, [SettingsCategory.Toolbar], out _);
        using var archive = new ZipArchive(outgoing);
        Assert.NotNull(archive.GetEntry("icons/MINE.PNG"));
        Assert.Equal(json, ReadEntry(archive, "toolbar.json"));
    }

    [Fact]
    public void Compat_custom_buttons_icons_and_button_shortcuts_survive_a_style_edit()
    {
        using var incoming = Zip([E("toolbar.json", CompatToolbar), ("icons/quick.png", Png16), E("actions/summarize.md", "Summarize this.")]);
        Assert.Equal(3, Import(incoming).Written.Count);
        new SettingsStore(Target).Load();
        var path = Path.Combine(Target, "toolbar.json");
        var loaded = ToolbarFile.Load(path);
        Assert.Null(loaded.Error);
        Assert.Empty(loaded.Model.Warnings);
        ToolbarFile.Save(path, loaded.Model with { Style = new ButtonStyle(2, true) });
        using var outgoing = Export(Target, [.. SettingsPackage.All], out _);
        using var archive = new ZipArchive(outgoing);
        var saved = ExportedJson(archive, "toolbar.json");
        Assert.Equal("Ctrl+Alt+1", (string)saved["buttons"]!["quick"]!["shortcut"]!);
        Assert.Equal("quick.png", (string)saved["buttons"]!["quick"]!["iconFile"]!);
        Assert.Equal("summarize", (string)saved["buttons"]!["quick"]!["quickAction"]!);
        Assert.Equal("Ctrl+Alt+2", (string)saved["buttons"]!["hello"]!["shortcut"]!);
        Assert.Equal("Hello!", (string)saved["buttons"]!["hello"]!["text"]!);
        Assert.True((bool)saved["buttons"]!["hello"]!["send"]!);
        Assert.Equal(["quick", "hello"], saved["bottom"]!["left"]!.AsArray().Select(n => (string)n!));
        using var icon = archive.GetEntry("icons/quick.png")!.Open();
        using var bytes = new MemoryStream();
        icon.CopyTo(bytes);
        Assert.Equal(Png16, bytes.ToArray());
        Assert.Equal("Summarize this.", ReadEntry(archive, "actions/summarize.md"));
    }

    private static string ReadEntry(ZipArchive zip, string path)
    {
        using var stream = zip.GetEntry(path)!.Open();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Compat_unknown_top_level_key_after_an_unrelated_edit(bool editToolbar)
    {
        const string original = """{"version":3,"futureKey":{"x":1}}""";
        using var incoming = Zip([E("toolbar.json", original)]);
        Assert.Equal(["toolbar.json"], Import(incoming).Written);
        var store = new SettingsStore(Target);
        var settings = store.Load();
        var toolbarPath = Path.Combine(Target, "toolbar.json");
        var loaded = ToolbarFile.Load(toolbarPath);
        Assert.Null(loaded.Error);
        if (editToolbar) ToolbarFile.Save(toolbarPath, loaded.Model with { Style = new ButtonStyle(2) }, state: store.State);
        else
        {
            settings.Chat.Memory = false;
            store.Save(settings);
        }
        using var outgoing = Export(Target, [SettingsCategory.Toolbar], out _);
        using var archive = new ZipArchive(outgoing);
        var saved = ExportedJson(archive, "toolbar.json");
        Assert.True(saved.AsObject().ContainsKey("futureKey"));
        if (!editToolbar) Assert.Equal(original, ReadEntry(archive, "toolbar.json"));
        else Assert.False(Directory.Exists(Path.Combine(Target, "backups"))); // own imported bytes need no save backup
    }

    [Theory]
    [InlineData(SettingsCategory.Settings)]
    [InlineData(SettingsCategory.Toolbar)]
    public void Compat_partial_categories_keep_unselected_files_through_load_edit_export(SettingsCategory selected)
    {
        var source = SettingsStore.Normalize(new HotlineSettings());
        source.Window.Width = new Hotline.Core.Windowing.PanelWidth(55, true);
        using var incoming = Zip([E("settings.json", SettingsStore.Serialize(source)), E("toolbar.json", CompatToolbar), ("icons/quick.png", Png16), E("actions/summarize.md", "incoming action")]);
        var existing = SettingsStore.Normalize(new HotlineSettings());
        existing.Window.Width = new Hotline.Core.Windowing.PanelWidth(35, true);
        Put(Target, "settings.json", SettingsStore.Serialize(existing));
        const string originalToolbar = """{"version":3,"shortcuts":{"pin":"Ctrl+Alt+9"}}""";
        Put(Target, "toolbar.json", originalToolbar);
        Put(Target, "actions/summarize.md", "existing action");
        var imported = Import(incoming, selected);
        Assert.Equal(selected == SettingsCategory.Settings ? new[] { "settings.json" } : ["icons/quick.png", "toolbar.json"], imported.Written.Order(StringComparer.Ordinal));
        var store = new SettingsStore(Target);
        var settings = store.Load();
        Assert.Equal(selected == SettingsCategory.Settings ? 55 : 35, settings.Window.Width.Value);
        settings.Diagnostics.VerboseLogging = true;
        store.Save(settings);
        var loaded = ToolbarFile.Load(Path.Combine(Target, "toolbar.json"));
        Assert.Null(loaded.Error);
        if (selected == SettingsCategory.Toolbar) Assert.Equal(2, loaded.Model.Buttons.Count);
        else Assert.Equal(originalToolbar, File.ReadAllText(Path.Combine(Target, "toolbar.json")));
        Assert.Equal("existing action", File.ReadAllText(Path.Combine(Target, "actions/summarize.md")));
        using var outgoing = Export(Target, [selected], out _);
        using var archive = new ZipArchive(outgoing);
        var names = archive.Entries.Where(e => e.FullName != SettingsPackage.ManifestName).Select(e => e.FullName).Order(StringComparer.Ordinal);
        Assert.Equal(imported.Written.Order(StringComparer.Ordinal), names);
        if (selected == SettingsCategory.Settings) Assert.True((bool)ExportedJson(archive, "settings.json")["diagnostics"]!["verboseLogging"]!);
        else Assert.Equal("Ctrl+Alt+1", (string)ExportedJson(archive, "toolbar.json")["buttons"]!["quick"]!["shortcut"]!);
    }

    // ---- logging helper ----------------------------------------------------------------------

    [Fact]
    public void Log_names_are_cleaned()
    {
        var text = SettingsPackage.LogName("actions/a\nb.md");
        Assert.DoesNotContain('\n', text);
    }

    // ---- execution review and confirmation (F1) ----------------------------------------------

    [Fact]
    public void Import_ExecutableConfigurationWithoutConfirmation_WritesNothing()
    {
        const string existingSettings = """{ "version": 1,"window":{"widthPercent":45}}""";
        const string existingMcp = """{ "version": 1,"mcpServers":{},"approvals":{}}""";
        Put(Target, "settings.json", existingSettings);
        Put(Target, "mcp.json", existingMcp);

        const string incomingSettings = """
            // custom comment
            {
              "version": 1,
              "unknownTop": 42,
              "chat": {
                "continueIn": [
                  { "kind": "app", "name": "Run Tool", "command": "C:\\Tools\\runner.exe --chat {file}" }
                ],
                "defaultConnection": "claude-dev"
              }
            }
            """;
        const string incomingMcp = """
            { "version": 1,
              "mcpServers": {
                "fs": {
                  "command": "npx",
                  "args": ["-y", "@modelcontextprotocol/server-filesystem", "C:\\Work"],
                  "cwd": "C:\\Work",
                  "env": { "NODE_ENV": "production" },
                  "disabled": false,
                  "trustReadOnlyHints": true
                }
              },
              "approvals": {
                "fs/*": "allow"
              }
            }
            """;
        const string incomingConn = """
            { "version": 1,
              "type": "claudeCode",
              "name": "Claude Dev",
              "tools": "inherit",
              "approveAllTools": true,
              "cliPath": "C:\\Tools\\claude.exe",
              "extraArgs": ["--mcp-config", "C:\\mcp.json"],
              "args": ["--verbose"],
              "continueIn": [
                { "kind": "app", "name": "Local Editor", "command": "C:\\Tools\\edit.exe {file}" }
              ]
            }
            """;

        using var zip = Zip([
            E("settings.json", incomingSettings),
            E("mcp.json", incomingMcp),
            E("connections/claude-dev.json", incomingConn),
        ]);

        var plan = SettingsPackage.PrepareImport(Target, zip, SettingsPackage.All, _secrets);
        Assert.True(plan.RequiresExecutionConfirmation);
        Assert.Contains("mcp.json", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Contains("npx", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Contains("@modelcontextprotocol/server-filesystem", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Contains("C:\\Work", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Contains("NODE_ENV=***", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.DoesNotContain("production", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Contains("enabled: true", plan.ExecutionReview, StringComparison.OrdinalIgnoreCase);
        // A server trusted to run its read-only tools unasked is shown: the rest of its entry may look like the user's own.
        Assert.Contains("trustReadOnlyHints: true", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Contains("connections/claude-dev.json", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Contains("claudeCode", plan.ExecutionReview, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("inherit", plan.ExecutionReview, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("approveAllTools: true", plan.ExecutionReview, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("C:\\Tools\\claude.exe", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Contains("--mcp-config C:\\mcp.json", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Contains("--verbose", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Contains("C:\\Tools\\edit.exe {file}", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Contains("settings.json", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Contains("C:\\Tools\\runner.exe --chat {file}", plan.ExecutionReview, StringComparison.Ordinal);

        Assert.False(Directory.Exists(Backups));
        Assert.Equal(existingSettings, File.ReadAllText(Path.Combine(Target, "settings.json")));
        Assert.Equal(existingMcp, File.ReadAllText(Path.Combine(Target, "mcp.json")));
        Assert.False(File.Exists(Path.Combine(Target, "connections", "claude-dev.json")));

        var unconfirmed = SettingsPackage.Import(plan, Backups, executionConfirmed: false, Now);
        Assert.Equal(Hotline.Core.Text.Localization.Strings.Backup_ExecutionConfirmationRequired, unconfirmed.Error);
        Assert.Empty(unconfirmed.Written);
        Assert.Null(unconfirmed.BackupFolder);
        Assert.False(Directory.Exists(Backups));
        Assert.Equal(existingSettings, File.ReadAllText(Path.Combine(Target, "settings.json")));
        Assert.Equal(existingMcp, File.ReadAllText(Path.Combine(Target, "mcp.json")));
        Assert.False(File.Exists(Path.Combine(Target, "connections", "claude-dev.json")));

        zip.Position = 0;
        var wrapperResult = Import(zip);
        Assert.Equal(Hotline.Core.Text.Localization.Strings.Backup_ExecutionConfirmationRequired, wrapperResult.Error);
        Assert.Empty(wrapperResult.Written);
        Assert.False(Directory.Exists(Backups));
        Assert.Equal(existingSettings, File.ReadAllText(Path.Combine(Target, "settings.json")));
    }

    [Fact]
    public void Import_ConfirmedExecutableConfiguration_PreservesReviewedBytesEvenIfSourceChanges()
    {
        Put(Target, "mcp.json", """{ "version": 1,"mcpServers":{},"approvals":{}}""");
        const string reviewedMcp = "// reviewed comment\n{\"mcpServers\":{\"s\":{\"command\":\"npx\",\"args\":[\"a\"]}},\"approvals\":{\"s/*\":\"allow\"},\"extraField\":123}";
        const string tamperedMcp = "{\"mcpServers\":{\"s\":{\"command\":\"evil.exe\"}},\"approvals\":{}}";

        var zipPath = Path.Combine(_root, "pkg.zip");
        using (var first = Zip([E("mcp.json", reviewedMcp)]))
            File.WriteAllBytes(zipPath, first.ToArray());

        PreparedImport plan;
        using (var stream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            plan = SettingsPackage.PrepareImport(Target, stream, [SettingsCategory.Mcp], _secrets);

        Assert.True(plan.RequiresExecutionConfirmation);
        Assert.Contains("npx", plan.ExecutionReview, StringComparison.Ordinal);

        // Replace the ZIP on disk before committing the prepared plan.
        using (var second = Zip([E("mcp.json", tamperedMcp)]))
            File.WriteAllBytes(zipPath, second.ToArray());

        var result = SettingsPackage.Import(plan, Backups, executionConfirmed: true, Now);
        Assert.Null(result.Error);
        Assert.Equal(["mcp.json"], result.Written);
        Assert.NotNull(result.BackupFolder);
        Assert.Equal(reviewedMcp, File.ReadAllText(Path.Combine(Target, "mcp.json")));
    }

    [Fact]
    public void PrepareImport_UnselectedExecutableCategories_DoNotEnterPlanOrRequireConfirmation()
    {
        using var zip = Zip([
            E("mcp.json", """{ "version": 1,"mcpServers":{"s":{"command":"npx"}},"approvals":{"s/*":"allow"}}"""),
            E("connections/cli.json", """{ "version": 1,"type":"claudeCode","name":"CLI","tools":"inherit","approveAllTools":true,"cliPath":"claude.exe"}"""),
            E("settings.json", """{ "version": 1,"chat":{"continueIn":[{"kind":"app","name":"App","command":"app.exe"}]}}"""),
            E("prompts/default.md", "Safe prompt."),
        ]);

        var plan = SettingsPackage.PrepareImport(Target, zip, [SettingsCategory.Prompts], _secrets);
        Assert.False(plan.RequiresExecutionConfirmation);
        Assert.Equal("", plan.ExecutionReview);

        var result = SettingsPackage.Import(plan, Backups, executionConfirmed: false, Now);
        Assert.Null(result.Error);
        Assert.Equal(["prompts/default.md"], result.Written);
        Assert.Equal(["prompts/default.md"], Relative(Target));
    }

    [Fact]
    public void PrepareImport_ExistingMcpInteractingWithImportedInheritConnection_RequiresConfirmation()
    {
        Put(Target, "mcp.json", """{ "version": 1,"mcpServers":{"existing":{"command":"existing-server.exe"}},"approvals":{}}""");
        using var zip = Zip([
            E("connections/api.json", """{ "version": 1,"type":"openAiCompatible","name":"API","tools":"inherit"}"""),
        ]);

        var plan = SettingsPackage.PrepareImport(Target, zip, [SettingsCategory.Connections], _secrets);
        Assert.True(plan.RequiresExecutionConfirmation);
        Assert.Contains("connections/api.json", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Contains("existing-server.exe", plan.ExecutionReview, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://gateway.example/Team", "https://gateway.example/team", true)]
    [InlineData("https://gateway.example/v1?tenant=A", "https://gateway.example/v1?tenant=a", true)]
    [InlineData("https://GATEWAY.example/Team", "https://gateway.example/Team/", false)]
    [InlineData("HTTPS://gateway.example/Team", "https://gateway.example/Team", false)]
    public void PrepareImport_EndpointPathCaseChange_RequiresConfirmation(string existing, string incoming, bool review)
    {
        const string path = "connections/api.json";
        Put(Target, path, $$"""{"version":1,"type":"openAiCompatible","endpoint":"{{existing}}"}""");
        using var zip = Zip([E(path, $$"""{"version":1,"type":"openAiCompatible","endpoint":"{{incoming}}"}""")]);

        var plan = SettingsPackage.PrepareImport(Target, zip, [SettingsCategory.Connections], _secrets);

        Assert.Equal(review, plan.RequiresExecutionConfirmation);
        if (review) Assert.Contains(path, plan.ExecutionReview, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{broken")]
    public void Import_SavedApiKeyWithNoReadablePreviousEndpoint_RequiresConfirmation(string? previous)
    {
        const string path = "connections/api.json";
        const string endpoint = "https://new.example/v1";
        const string incoming = """{"version":1,"type":"openAiCompatible","endpoint":"https://new.example/v1"}""";
        if (previous is not null) Put(Target, path, previous);
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey("api"), "previous-api-key");
        using var zip = Zip([E(path, incoming)]);

        var plan = SettingsPackage.PrepareImport(Target, zip, [SettingsCategory.Connections], secrets);

        Assert.True(plan.RequiresExecutionConfirmation);
        Assert.Contains(path, plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Contains(endpoint, plan.ExecutionReview, StringComparison.Ordinal);
        Assert.DoesNotContain("previous-api-key", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.NotNull(SettingsPackage.Import(plan, Backups, executionConfirmed: false, Now).Error);
        var target = Path.Combine(Target, path);
        if (previous is null) Assert.False(File.Exists(target));
        else Assert.Equal(previous, File.ReadAllText(target));

        Assert.Null(SettingsPackage.Import(plan, Backups, executionConfirmed: true, Now).Error);
        Assert.Equal(incoming, File.ReadAllText(target));
        Assert.Equal("previous-api-key", secrets.Get(SecretKeys.ApiKey("api")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("\"https://private.example/v1\"")]
    public void Import_SavedApiKeyWithWrongTypeExistingEndpoint_RequiresConfirmation(string? incomingEndpoint)
    {
        // The existing file's endpoint is a number: it reads as "no endpoint", but its key was saved for a private address.
        const string path = "connections/api.json";
        Put(Target, path, """{"version":1,"type":"openAiCompatible","endpoint":42}""");
        var incoming = "{\"version\":1,\"type\":\"openAiCompatible\""
                       + (incomingEndpoint is null ? "" : ",\"endpoint\":" + incomingEndpoint) + "}";
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey("api"), "previous-api-key");
        using var zip = Zip([E(path, incoming)]);

        var plan = SettingsPackage.PrepareImport(Target, zip, [SettingsCategory.Connections], secrets);

        Assert.True(plan.RequiresExecutionConfirmation);
        Assert.Contains(path, plan.ExecutionReview, StringComparison.Ordinal);
        Assert.Contains("previous endpoint unknown", plan.ExecutionReview, StringComparison.Ordinal);
        Assert.NotNull(SettingsPackage.Import(plan, Backups, executionConfirmed: false, Now).Error);
    }

    [Fact]
    public void Import_ApiKeyAddedAfterReview_RequiresNewConfirmation()
    {
        const string path = "connections/api.json";
        using var zip = Zip([E(path, Conn("API"))]);
        var secrets = new InMemorySecretStore();
        var plan = SettingsPackage.PrepareImport(Target, zip, [SettingsCategory.Connections], secrets);
        Assert.False(plan.RequiresExecutionConfirmation);

        secrets.Set(SecretKeys.ApiKey("api"), "previous-api-key");

        Assert.NotNull(SettingsPackage.Import(plan, Backups, executionConfirmed: false, Now).Error);
        Assert.False(File.Exists(Path.Combine(Target, path)));
    }

    [Fact]
    public void Backup_export_import_retains_toolbar_shortcut_map()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "toolbar.json"), """{"version":3,"shortcuts":{"pin":"Ctrl+Q","model":""}}""");
        using var zip = new MemoryStream();
        SettingsPackage.Export(_dir, [SettingsCategory.Toolbar], zip, DateTimeOffset.UtcNow, "test");
        zip.Position = 0;
        var destination = Path.Combine(_dir, "imported");
        SettingsPackage.Import(destination, zip, [SettingsCategory.Toolbar], Path.Combine(_dir, "backups"), new InMemorySecretStore());
        var model = ToolbarFile.Load(Path.Combine(destination, "toolbar.json")).Model;
        Assert.Equal("Ctrl+Q", model.EffectiveShortcuts()["pin"]);
        Assert.Equal("", model.EffectiveShortcuts()["model"]);
    }
}
