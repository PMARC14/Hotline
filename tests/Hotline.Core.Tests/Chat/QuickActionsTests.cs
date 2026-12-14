using Hotline.Core.Chat;

namespace Hotline.Core.Tests.Chat;

public sealed class QuickActionsTests : TempDirTest
{
    private string Actions => Path.Combine(_dir, "actions");

    private QuickActions Ready()
    {
        var actions = new QuickActions(Actions);
        actions.EnsureDefaults();
        return actions;
    }

    private IEnumerable<string> BackedUp(string name) =>
        Directory.Exists(Path.Combine(_dir, "backups")) ? Directory.EnumerateFiles(Path.Combine(_dir, "backups"), name + ".md", SearchOption.AllDirectories) : [];

    [Fact]
    public void Delete_keeps_a_copy_in_a_backup_set_and_leaves_the_file_when_that_fails()
    {
        var actions = Ready();
        File.WriteAllText(actions.PathFor("mine"), "my careful action");
        Assert.True(actions.Delete("mine"));
        Assert.False(File.Exists(actions.PathFor("mine")));
        Assert.Equal("my careful action", File.ReadAllText(Assert.Single(BackedUp("mine"))));

        File.WriteAllText(actions.PathFor("other"), "other action");
        Directory.Delete(Path.Combine(_dir, "backups"), recursive: true);
        File.WriteAllText(Path.Combine(_dir, "backups"), "not a folder");
        Assert.Throws<IOException>(() => actions.Delete("other"));
        Assert.True(File.Exists(actions.PathFor("other")));
    }

    [Fact]
    public void Restore_defaults_backs_up_an_old_default_before_replacing_it_and_skips_it_when_it_cannot()
    {
        var actions = Ready();
        var old = QuickActions.PreviousDefaults["translate"][0];
        File.WriteAllText(actions.PathFor("translate"), old + "\n");
        actions.RestoreDefaults();
        Assert.Equal(old, File.ReadAllText(Assert.Single(BackedUp("translate"))).Trim());
        Assert.NotEqual(old, File.ReadAllText(actions.PathFor("translate")).Trim());

        File.WriteAllText(actions.PathFor("explain"), QuickActions.PreviousDefaults["explain"][0] + "\n");
        Directory.Delete(Path.Combine(_dir, "backups"), recursive: true);
        File.WriteAllText(Path.Combine(_dir, "backups"), "not a folder");
        actions.RestoreDefaults();
        Assert.Equal(QuickActions.PreviousDefaults["explain"][0], File.ReadAllText(actions.PathFor("explain")).Trim());
    }

    [Fact]
    public void First_run_writes_the_defaults_once()
    {
        var actions = Ready();
        Assert.Equal(["bullets", "explain", "fix", "formal", "reply", "shorter", "summarize", "translate"], actions.List().Select(a => a.Name));
        File.Delete(Path.Combine(Actions, "fix.md"));
        actions.EnsureDefaults(); // a deleted default stays deleted
        Assert.DoesNotContain(actions.List(), a => a.Name == "fix");
    }

    [Fact]
    public void Users_add_actions_by_dropping_in_files_and_they_apply_live()
    {
        var actions = Ready();
        File.WriteAllText(Path.Combine(Actions, "tone.md"), "\n\nMake the text below friendlier.\nKeep it short.");
        var tone = Assert.Single(actions.List(), a => a.Name == "tone");
        Assert.Equal("Make the text below friendlier.", tone.Description);
        Assert.Equal("Make the text below friendlier.\nKeep it short.", tone.Instruction);
    }

    [Fact]
    public void Empty_unsafe_or_non_md_files_are_ignored()
    {
        Directory.CreateDirectory(Actions);
        File.WriteAllText(Path.Combine(Actions, "blank.md"), "  \n");
        File.WriteAllText(Path.Combine(Actions, "notes.txt"), "x");
        File.WriteAllText(Path.Combine(Actions, "two words.md"), "x");
        Assert.Empty(new QuickActions(Actions).List());
    }

    [Fact]
    public void A_missing_folder_lists_nothing() => Assert.Empty(new QuickActions(Actions).List());

    [Theory]
    [InlineData("/tr", "tr")]
    [InlineData("/", "")]
    [InlineData("/Translate", "Translate")]
    [InlineData("hello", null)]
    [InlineData("/translate hello", null)] // past the name: no list
    [InlineData(" /tr", null)]
    [InlineData("/a/b", null)]
    public void Suggestion_query_is_the_name_being_typed_only_in_a_leading_command(string text, string? query) =>
        Assert.Equal(query, QuickActions.SuggestionQuery(text));

    [Fact]
    public void Matches_by_prefix_case_insensitively()
    {
        var actions = Ready();
        Assert.Equal(["summarize"], actions.Matching("SU").Select(a => a.Name));
        Assert.Equal(10, actions.Matching("").Count); // the eight defaults + the built-ins /remember and /resume
    }

    [Theory]
    [InlineData("/fix  teh cat sat\nsecond line", false, "fix", "\n\n---\n\nteh cat sat\nsecond line")]
    [InlineData("/summarize", true, "summarize", "\n\nApply this to the attached content.")]
    [InlineData("/explain ", false, "explain", null)]
    [InlineData("/unknown hi", false, null, null)]
    [InlineData("hi /fix", false, null, null)]
    [InlineData("/fixit now", false, null, null)]
    public void Expanding_a_command_preserves_its_action_text_and_attachment_rules(
        string input, bool hasAttachments, string? expectedAction, string? suffix)
    {
        var actions = Ready();
        var result = actions.Expand(input, hasAttachments);
        if (expectedAction is null) { Assert.Null(result); return; }
        Assert.NotNull(result);
        Assert.Equal(expectedAction, result.Value.Action.Name);
        Assert.Equal(suffix is null ? null : actions.List().Single(a => a.Name == expectedAction).Instruction + suffix, result.Value.Text);
    }

    [Fact]
    public void Edits_apply_on_the_next_use_even_with_the_list_cached()
    {
        var actions = Ready();
        _ = actions.List();
        var path = Path.Combine(Actions, "fix.md");
        File.WriteAllText(path, "Fix it differently.");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1)); // file systems with coarse timestamps
        Assert.Equal("Fix it differently.", actions.List().Single(a => a.Name == "fix").Instruction);
    }

    [Fact]
    public void Oversized_files_are_ignored()
    {
        Directory.CreateDirectory(Actions);
        File.WriteAllText(Path.Combine(Actions, "huge.md"), new string('x', QuickActions.MaxFileBytes + 1));
        Assert.Empty(new QuickActions(Actions).List());
    }

    [Fact]
    public void A_file_locked_during_a_read_is_picked_up_on_the_next_use()
    {
        var actions = Ready();
        using (new FileStream(Path.Combine(Actions, "fix.md"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.DoesNotContain(actions.List(), a => a.Name == "fix");
        Assert.Contains(actions.List(), a => a.Name == "fix");
    }

    [Fact]
    public void Create_and_delete_from_settings()
    {
        var actions = Ready();
        var name = actions.Create();
        Assert.Equal("my-action", name);
        Assert.Equal("my-action-2", actions.Create());
        Assert.Contains(actions.List(), a => a.Name == "my-action");
        Assert.True(File.Exists(actions.PathFor("my-action")));
        Assert.True(actions.Delete("my-action"));
        Assert.False(actions.Delete("../escape"));
        Assert.DoesNotContain(actions.List(), a => a.Name == "my-action");
    }

    [Fact]
    public void Restore_adds_missing_defaults_and_updates_untouched_old_ones_but_keeps_edits()
    {
        Directory.CreateDirectory(Actions);
        // An install from before this version: the old four, one of them edited, one deleted.
        File.WriteAllText(Path.Combine(Actions, "translate.md"), QuickActions.PreviousDefaults["translate"][0] + "\n");
        File.WriteAllText(Path.Combine(Actions, "fix.md"), "Fix it my way.\n");
        File.WriteAllText(Path.Combine(Actions, "summarize.md"), QuickActions.DefaultText("summarize") + "\n"); // already current
        var actions = new QuickActions(Actions);

        Assert.Equal(6, actions.RestoreDefaults()); // explain + the four new ones, and translate updated
        var list = actions.List();
        Assert.Equal(["bullets", "explain", "fix", "formal", "reply", "shorter", "summarize", "translate"], list.Select(a => a.Name));
        Assert.Equal("Fix it my way.", list.Single(a => a.Name == "fix").Instruction); // edits are never touched
        Assert.Equal(QuickActions.DefaultText("translate"), list.Single(a => a.Name == "translate").Instruction);
        Assert.Equal(0, actions.RestoreDefaults()); // nothing left to do
    }

    [Fact]
    public void Untouched_defaults_and_built_ins_describe_themselves_in_the_interface_language()
    {
        var actions = Ready();
        File.WriteAllText(Path.Combine(Actions, "fix.md"), "Fix it my way.\nAnd more.\n");
        var all = actions.Matching("");
        Assert.Equal(Hotline.Core.Text.Localization.Strings.Action_translate_Desc, all.Single(a => a.Name == "translate").Description);
        Assert.Equal(Hotline.Core.Text.Localization.Strings.Action_remember_Desc, all.Single(a => a.Name == "remember").Description);
        Assert.Equal(Hotline.Core.Text.Localization.Strings.Action_resume_Desc, all.Single(a => a.Name == "resume").Description);
        Assert.Equal("Fix it my way.", all.Single(a => a.Name == "fix").Description); // edited: its own first line
    }

    [Fact]
    public void Every_default_has_a_translated_description()
    {
        foreach (var name in QuickActions.DefaultNames)
            Assert.False(string.IsNullOrWhiteSpace(Hotline.Core.Text.Localization.L.Get("Action_" + name + "_Desc")), name);
    }

    [Theory]
    [InlineData("fix", "fix-it", true)]
    [InlineData("fix", "Fix", true)]        // only the case changes (Windows file names ignore case)
    [InlineData("fix", "explain", false)]   // taken
    [InlineData("fix", "remember", false)]  // a built-in
    [InlineData("fix", "no spaces", false)] // not a file-safe name
    [InlineData("missing", "other", false)]
    public void Rename(string from, string to, bool ok)
    {
        var actions = Ready();
        Assert.Equal(ok, actions.Rename(from, to));
        if (ok) Assert.Contains(actions.List(), a => a.Name == to);
    }

    [Theory]
    [InlineData("fix", true)]
    [InlineData("to-do_2", true)]
    [InlineData("résumé", true)]
    [InlineData("fix my", false)]
    [InlineData("a.b", false)]
    [InlineData("", false)]
    [InlineData("../x", false)]
    public void Names_are_what_the_command_line_parses(string name, bool valid) => Assert.Equal(valid, QuickActions.IsName(name));

    [Fact]
    public void Apply_finds_the_action_by_its_name_without_parsing_text()
    {
        var actions = Ready();
        var result = actions.Apply("fix", "  /remember this  ", hasAttachments: false);
        Assert.Equal("fix", result?.Action.Name);
        Assert.EndsWith("\n\n---\n\n/remember this", result?.Text);
        Assert.Null(actions.Apply("fix", "", hasAttachments: false)?.Text); // nothing to apply it to
        Assert.Null(actions.Apply("nope", "x", hasAttachments: false));
        Assert.Null(actions.Apply("remember", "x", hasAttachments: false)); // Hotline's own command, not a file
        Assert.Null(actions.Apply("fix my", "x", hasAttachments: false));
    }
}
