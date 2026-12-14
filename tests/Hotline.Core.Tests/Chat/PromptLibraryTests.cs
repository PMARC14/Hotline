using Hotline.Core.Chat;

namespace Hotline.Core.Tests.Chat;

public sealed class PromptLibraryTests : TempDirTest
{
    private string Prompts => Path.Combine(_dir, "prompts");

    private PromptLibrary NewLib()
    {
        var lib = new PromptLibrary(Prompts);
        lib.EnsureDefault();
        return lib;
    }

    [Fact]
    public void Ensure_default_creates_file_once_without_overwriting_edits()
    {
        var lib = new PromptLibrary(Prompts);
        lib.EnsureDefault();
        Assert.Equal(PromptLibrary.DefaultText, lib.Read("default"));
        File.WriteAllText(lib.PathFor("default"), "my edits");
        lib.EnsureDefault();
        Assert.Equal("my edits", lib.Read("default"));
    }

    private IEnumerable<string> BackedUp(string name) =>
        Directory.Exists(Path.Combine(_dir, "backups")) ? Directory.EnumerateFiles(Path.Combine(_dir, "backups"), name + ".md", SearchOption.AllDirectories) : [];

    [Fact]
    public void Delete_keeps_a_copy_in_a_backup_set()
    {
        var lib = NewLib();
        File.WriteAllText(lib.PathFor("mine"), "my careful prompt");
        Assert.True(lib.Delete("mine"));
        Assert.False(File.Exists(lib.PathFor("mine")));
        Assert.Equal("my careful prompt", File.ReadAllText(Assert.Single(BackedUp("mine"))));
    }

    [Fact]
    public void Delete_leaves_the_prompt_when_it_cannot_be_backed_up()
    {
        var lib = NewLib();
        File.WriteAllText(lib.PathFor("mine"), "my careful prompt");
        File.WriteAllText(Path.Combine(_dir, "backups"), "not a folder"); // the backup folder can't be created
        Assert.Throws<IOException>(() => lib.Delete("mine"));
        Assert.Equal("my careful prompt", File.ReadAllText(lib.PathFor("mine")));
    }

    [Fact]
    public void List_puts_default_first_then_alphabetical()
    {
        var lib = NewLib();
        File.WriteAllText(lib.PathFor("zeta"), "z");
        File.WriteAllText(lib.PathFor("alpha"), "a");
        Assert.Equal(["default", "alpha", "zeta"], lib.List());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("missing")]
    [InlineData("../evil")]
    [InlineData("blank")] // exists, but only whitespace
    public void Missing_or_unsafe_names_fall_back_to_default(string? name)
    {
        var lib = NewLib();
        File.WriteAllText(lib.PathFor("blank"), "   ");
        Assert.Equal(PromptLibrary.DefaultText, lib.Read(name));
    }

    [Fact]
    public void Read_for_chat_uses_connection_override_and_optional_memory_without_creating_files()
    {
        var lib = NewLib();
        File.WriteAllText(lib.PathFor("chat"), "Chat prompt.");
        File.WriteAllText(lib.PathFor("connection"), "Connection prompt.");
        var memory = new MemoryStore(Path.Combine(_dir, "memory.md"));

        Assert.Equal("Chat prompt.", lib.ReadForChat(null, "chat", memory));
        Assert.False(File.Exists(memory.Path));

        File.WriteAllText(memory.Path, "- Metric units");
        Assert.Equal("Connection prompt.", lib.ReadForChat("connection", "chat", null));
        Assert.Equal(MemoryStore.Compose("Connection prompt.", "- Metric units"),
            lib.ReadForChat("connection", "chat", memory));
    }

    [Fact]
    public void Create_copies_default_with_unique_name_and_delete_protects_default()
    {
        var lib = NewLib();
        var a = lib.Create();
        var b = lib.Create();
        Assert.Equal(("prompt", "prompt-2"), (a, b));
        Assert.Equal(PromptLibrary.DefaultText, lib.Read("prompt"));
        Assert.True(lib.Delete("prompt"));
        Assert.False(lib.Delete("default"));
        Assert.DoesNotContain("prompt", lib.List());
    }

    [Theory]
    [InlineData("work notes", true)]
    [InlineData("code-review_2", true)]
    [InlineData("../x", false)]
    [InlineData("a:b", false)]
    [InlineData("", false)]
    [InlineData("name\n", false)]
    public void Name_validation(string name, bool ok) => Assert.Equal(ok, PromptLibrary.IsValidName(name));

    [Fact]
    public void The_default_name_is_case_insensitive()
    {
        var lib = new PromptLibrary(_dir);
        lib.EnsureDefault();
        Assert.False(lib.Delete("Default")); // the same file on Windows
        Assert.True(File.Exists(lib.PathFor("default")));
        Assert.Equal(["default"], lib.List());
    }
}
