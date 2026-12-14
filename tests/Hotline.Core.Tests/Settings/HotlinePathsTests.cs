using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Settings;

public sealed class HotlinePathsTests : TempDirTest
{

    [Fact]
    public void Data_directory_is_dot_hotline_in_profile()
        => Assert.Equal(Path.Combine(@"C:\Users\me", ".hotline"), HotlinePaths.DataDirectory(@"C:\Users\me"));

    [Fact]
    public void Migrates_settings_and_history_once()
    {
        var legacy = Path.Combine(_dir, "legacy");
        var data = Path.Combine(_dir, ".hotline");
        Directory.CreateDirectory(Path.Combine(legacy, "history"));
        File.WriteAllText(Path.Combine(legacy, "settings.json"), "{\"x\":1}");
        File.WriteAllText(Path.Combine(legacy, "history", "c1.jsonl"), "line");

        Assert.True(HotlinePaths.MigrateFromLegacy(legacy, data));
        Assert.Equal("{\"x\":1}", File.ReadAllText(Path.Combine(data, "settings.json")));
        Assert.Equal("line", File.ReadAllText(Path.Combine(data, "history", "c1.jsonl")));

        File.WriteAllText(Path.Combine(legacy, "settings.json"), "{\"x\":2}");
        Assert.False(HotlinePaths.MigrateFromLegacy(legacy, data)); // new location wins from now on
        Assert.Equal("{\"x\":1}", File.ReadAllText(Path.Combine(data, "settings.json")));
    }

    [Fact]
    public void Nothing_to_migrate_is_fine()
        => Assert.False(HotlinePaths.MigrateFromLegacy(Path.Combine(_dir, "none"), Path.Combine(_dir, ".hotline")));

    [Fact]
    public void Existing_history_file_does_not_abort_migration()
    {
        var legacy = Path.Combine(_dir, "legacy");
        var data = Path.Combine(_dir, ".hotline");
        Directory.CreateDirectory(Path.Combine(legacy, "history"));
        Directory.CreateDirectory(Path.Combine(data, "history"));
        File.WriteAllText(Path.Combine(legacy, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(legacy, "history", "a.jsonl"), "old");
        File.WriteAllText(Path.Combine(legacy, "history", "b.jsonl"), "b");
        File.WriteAllText(Path.Combine(data, "history", "a.jsonl"), "already here");

        Assert.True(HotlinePaths.MigrateFromLegacy(legacy, data));
        Assert.Equal("already here", File.ReadAllText(Path.Combine(data, "history", "a.jsonl")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(data, "history", "b.jsonl")));
        Assert.True(File.Exists(Path.Combine(data, "settings.json")));
        Assert.False(File.Exists(Path.Combine(data, "settings.json.migrating")));
    }
}
