using System.Text.RegularExpressions;
using Hotline.Core.Files;

namespace Hotline.Core.Chat;

/// <summary>System prompts as editable Markdown files: %USERPROFILE%\.hotline\prompts\&lt;name&gt;.md.</summary>
public sealed partial class PromptLibrary(string directory)
{
    public const string DefaultName = "default";
    public const string DefaultText =
        "You are Hotline, a fast desktop assistant opened from the Windows Copilot key. Answer directly and concisely in Markdown.";

    public string Directory => directory;

    public static bool IsValidName(string name) => SafeName().IsMatch(name);

    // "Default.md" is the same file as "default.md" on Windows.
    private static bool IsDefault(string name) => name.Equals(DefaultName, StringComparison.OrdinalIgnoreCase);

    public string PathFor(string name) => Path.Combine(directory, name + ".md");

    public void EnsureDefault()
    {
        System.IO.Directory.CreateDirectory(directory);
        if (!File.Exists(PathFor(DefaultName))) File.WriteAllText(PathFor(DefaultName), DefaultText);
    }

    public IReadOnlyList<string> List()
    {
        if (!System.IO.Directory.Exists(directory)) return [DefaultName];
        List<string> names;
        try
        {
            names = System.IO.Directory.EnumerateFiles(directory, "*.md").Select(Path.GetFileNameWithoutExtension)
                .OfType<string>().Where(IsValidName).Where(n => !IsDefault(n)).Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { names = []; } // the folder went away or is locked down
        names.Insert(0, DefaultName);
        return names;
    }

    /// <summary>The prompt text; missing, unsafe or empty prompts fall back to default.md, then to the built-in text.</summary>
    public string Read(string? name)
    {
        foreach (var candidate in new[] { name, DefaultName })
        {
            if (candidate is null || !IsValidName(candidate)) continue;
            try
            {
                var path = PathFor(candidate);
                if (File.Exists(path) && File.ReadAllText(path) is { } text && !string.IsNullOrWhiteSpace(text)) return text.Trim();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return DefaultText;
    }

    public string ReadForChat(string? connectionPrompt, string? defaultPrompt, MemoryStore? memory) =>
        MemoryStore.Compose(Read(connectionPrompt ?? defaultPrompt), memory?.Read() ?? "");

    /// <summary>Creates a new prompt (a copy of the default text) with a unique name; returns the name.</summary>
    public string Create(string? baseName = null)
    {
        System.IO.Directory.CreateDirectory(directory);
        var stem = baseName is not null && IsValidName(baseName) ? baseName : "prompt";
        var name = stem;
        for (var i = 2; File.Exists(PathFor(name)); i++) name = $"{stem}-{i}";
        File.WriteAllText(PathFor(name), Read(DefaultName));
        return name;
    }

    /// <summary>Removes a custom prompt through a backup set (the data folder's backups). False when it can't be removed
    /// (the default, an unsafe name, missing); an IOException when the backup or the delete failed and the file stays.</summary>
    public bool Delete(string name)
    {
        if (IsDefault(name) || !IsValidName(name) || !File.Exists(PathFor(name))) return false;
        BackupSet.DeleteWithBackup(Path.GetDirectoryName(Path.GetFullPath(directory))!, PathFor(name));
        return true;
    }

    [GeneratedRegex(@"^[\w\- ]+\z")]
    private static partial Regex SafeName();
}
