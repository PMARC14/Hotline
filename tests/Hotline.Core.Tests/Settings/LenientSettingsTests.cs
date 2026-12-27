using System.Text;
using System.Text.Json.Nodes;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Settings;

/// <summary>A broken settings file costs only the broken field: the rest of the file applies and one warning says what.</summary>
public sealed class LenientSettingsTests : TempDirTest
{

    private string SettingsPath => Path.Combine(_dir, SettingsStore.FileName);
    private string Conn(string id) => Path.Combine(_dir, "connections", id + ".json");
    private void Write(string text) { Directory.CreateDirectory(_dir); File.WriteAllText(SettingsPath, text); }
    private void WriteConn(string id, string text) { Directory.CreateDirectory(Path.Combine(_dir, "connections")); File.WriteAllText(Conn(id), text); if (!File.Exists(SettingsPath)) File.WriteAllText(SettingsPath, """{"version":1}"""); }

    // Settings the tests set in the file to prove the rest of it is still read: (path, JSON, the same change on the expected settings).
    private static readonly (string Path, string Json, Action<HotlineSettings> Apply)[] Markers =
    [
        ("general.language", "\"de\"", s => s.General.Language = "de"),
        ("diagnostics.verboseLogging", "true", s => s.Diagnostics.VerboseLogging = true),
        ("window.hideOnBlur", "false", s => s.Window.HideOnBlur = false),
        ("window.anchor.y", "0.3", s => s.Window.Anchor.Y = 0.3),
        ("chat.saveHistory", "false", s => s.Chat.SaveHistory = false),
        ("activation.fallbackHotkey", "\"Ctrl+Alt+H\"", s => s.Activation.FallbackHotkey = "Ctrl+Alt+H"),
    ];

    private static void SetPath(JsonObject root, string path, JsonNode? value)
    {
        var parts = path.Split('.');
        var node = root;
        foreach (var part in parts[..^1]) node = (JsonObject)(node[part] ??= new JsonObject());
        node[parts[^1]] = value;
    }

    /// <summary>A file with the markers plus the bad value at <paramref name="badPath"/>, and the settings it must produce apart from that.</summary>
    private (string Text, HotlineSettings Expected) FileWith(string badPath, string badJson)
    {
        var root = new JsonObject { ["version"] = 1 };
        var expected = new HotlineSettings();
        foreach (var (path, json, apply) in Markers)
        {
            if (path == badPath || path.StartsWith(badPath + ".", StringComparison.Ordinal)) continue; // inside the broken part
            SetPath(root, path, JsonNode.Parse(json));
            apply(expected);
        }
        SetPath(root, badPath, JsonNode.Parse(badJson));
        return (root.ToJsonString(), SettingsStore.Normalize(expected));
    }

    public static TheoryData<string, string> BadFields => new()
    {
        // unknown enum words, and numbers where an enum belongs
        { "window.theme", "\"mauve\"" }, { "window.theme", "7" },
        { "window.backdrop", "\"glass\"" }, { "window.scrollbar", "{\"a\":1}" },
        { "window.growDirection", "true" }, { "activation.tap", "\"Teleport\"" }, { "activation.tap", "42" }, { "activation.hold", "42" },
        { "window.growMode", "\"huge\"" }, { "chat.ocr", "1" }, { "chat.memoryTool", "\"sometimes\"" },
        // a number given as a string, a string given as a number, null where it isn't allowed
        { "window.width", "\"25\"" }, { "window.tintOpacity", "\"0.5\"" }, { "window.fontSize", "\"big\"" },
        { "window.fontSize", "true" }, { "window.accent", "5" },
        { "window.alwaysOnTop", "\"yes\"" }, { "window.fontFamily", "7" }, { "general.language", "5" },
         { "general.supportReminder", "\"no\"" }, { "activation.fallbackHotkey", "5" },
         { "chat.thinkingDelayMs", "\"700\"" }, { "chat.order", "\"a\"" },
        { "chat.order", "[1,2]" },
        // numbers that don't fit, fractions where a whole number belongs
        { "window.maxWidth", "99999999999" }, { "window.minHeight", "3.5" }, { "window.minWidth", "1e999" },
        { "chat.maxImagePixels", "-99999999999" }, { "chat.historyListSize", "1e30" },
        // an object where a scalar belongs, a scalar or array where an object belongs
        { "window.width", "{\"x\":1}" }, { "window.anchor", "\"top\"" }, { "window.anchor.x", "\"left\"" },
        { "window.anchor.monitor", "[1]" }, { "diagnostics", "[]" }, { "diagnostics.verboseLogging", "{}" },
        { "general", "5" }, { "chat", "\"x\"" },
        // the Continue in list: not an array
        { "chat.continueIn", "\"x\"" }, { "chat.continueIn", "{}" },
    };

    [Theory]
    [MemberData(nameof(BadFields))]
    public void One_bad_field_keeps_its_default_and_the_rest_of_the_file_applies(string badPath, string badJson)
    {
        var (text, expected) = FileWith(badPath, badJson);
        Write(text);

        var store = new SettingsStore(_dir);
        var loaded = store.Load();

        Assert.Equal(SettingsStore.Serialize(expected), SettingsStore.Serialize(loaded));
        var problem = Assert.Single(store.SettingsProblems);
        Assert.Contains(badPath, problem);
        Assert.Null(store.SettingsError);
        Assert.Equal(text, File.ReadAllText(SettingsPath)); // the user's file is not rewritten
        // the same file read live gives the same answer
        var live = new SettingsStore(_dir).TryRead();
        Assert.NotNull(live);
        Assert.Equal(SettingsStore.Serialize(expected), SettingsStore.Serialize(live));
    }

    [Theory]
    [InlineData("window.fontSize", "5", 10)]
    [InlineData("window.fontSize", "500", 32)]
    [InlineData("chat.maxImagePixels", "10", 256)]
    public void A_number_outside_its_limits_is_reported_and_pulled_in(string path, string json, int pulledTo)
    {
        var (text, _) = FileWith(path, json);
        Write(text);
        var store = new SettingsStore(_dir);
        var s = store.Load();
        var problem = Assert.Single(store.SettingsProblems);
        Assert.Contains(path, problem);
        Assert.Equal(pulledTo, path == "window.fontSize" ? s.Window.FontSize : s.Chat.MaxImagePixels);
    }

    [Fact]
    public void The_warning_names_the_file_the_field_and_a_short_clean_value()
    {
        var long_ = new string('x', 200);
        Write($$"""{ "version": 1, "window": { "backdrop": "glass\nINFO forged {{long_}}" } }""");
        var store = new SettingsStore(_dir);
        store.Load();
        var problem = Assert.Single(store.SettingsProblems);
        Assert.Contains("settings.json", problem);
        Assert.Contains("window.backdrop", problem);
        Assert.Contains("glass", problem);
        Assert.DoesNotContain('\n', problem);
        Assert.True(problem.Length < 300, problem);
    }

    [Fact]
    public void A_secret_shaped_value_is_never_quoted_whole()
    {
        Write("""{ "version": 1, "window": { "backdrop": "sk-abcdefghijklmnopqrstuvwxyz0123456789" } }""");
        var store = new SettingsStore(_dir);
        store.Load();
        Assert.DoesNotContain("abcdefghijklmnop", Assert.Single(store.SettingsProblems));
    }

    [Fact]
    public void At_most_fifty_problems_are_recorded()
    {
        var rules = new JsonObject();
        for (var i = 0; i < 60; i++) rules["server/tool" + i] = 42;
        Write(new JsonObject { ["version"] = 1, ["tools"] = new JsonObject { ["approvals"] = rules } }.ToJsonString());
        var store = new SettingsStore(_dir);
        store.Load();
        Assert.Equal(50, store.SettingsProblems.Count);
    }

    [Fact]
    public void A_key_given_twice_uses_the_last_and_says_so()
    {
        Write("""{ "version": 1, "window": { "theme": "dark", "Theme": "light", "hideOnBlur": false } }""");
        var store = new SettingsStore(_dir);
        var s = store.Load();
        Assert.Equal(ThemeChoice.Light, s.Window.Theme);
        Assert.False(s.Window.HideOnBlur);
        Assert.Contains("window.theme", Assert.Single(store.SettingsProblems));

        Write("""{ "version": 1, "window": { "theme": "dark" }, "Window": { "hideOnBlur": false } }""");
        var again = new SettingsStore(_dir);
        var t = again.Load(); // a section given twice: the last one is the section, as before
        Assert.Equal(ThemeChoice.System, t.Window.Theme);
        Assert.False(t.Window.HideOnBlur);
        Assert.Contains("window", Assert.Single(again.SettingsProblems));
    }

    [Fact]
    public void Comments_trailing_commas_and_a_byte_order_mark_are_fine_and_silent()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SettingsPath, "// my settings\n{ /* c */ \"version\":1, \"window\": { \"theme\": \"dark\", }, \"activation\": { \"fallbackHotkey\": \"Ctrl+Alt+H\", }, }", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var store = new SettingsStore(_dir);
        var s = store.Load();
        Assert.Equal(ThemeChoice.Dark, s.Window.Theme);
        Assert.Equal("Ctrl+Alt+H", s.Activation.FallbackHotkey);
        Assert.Empty(store.SettingsProblems);
        Assert.Null(store.SettingsError);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n\t ")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"text\"")]
    [InlineData("42")]
    [InlineData("{ not json")]
    [InlineData("{ \"version\":1, \"window\": { \"theme\": \"dark\"")]
    public void A_file_that_is_not_a_json_object_is_kept_as_it_is_and_reported(string content)
    {
        Write(content);
        var store = new SettingsStore(_dir);
        var s = store.Load();
        Assert.Equal(ThemeChoice.System, s.Window.Theme);
        Assert.Equal(Hotline.Core.Activation.KeyAction.TogglePopup, s.Activation.Tap);
        Assert.NotNull(store.SettingsError);
        Assert.True(store.SettingsFileDamaged);
        Assert.Equal(content, File.ReadAllText(SettingsPath));
        Assert.False(File.Exists(SettingsPath + ".bad"));
        Assert.Null(new SettingsStore(_dir).TryRead()); // live: the settings in force stay
    }

    [Fact]
    public void A_start_with_the_same_broken_file_does_not_pile_up_copies()
    {
        Write("{ broken");
        new SettingsStore(_dir).Load();
        new SettingsStore(_dir).Load();
        Assert.Empty(Directory.GetFiles(_dir, "settings.json*.bad"));
    }

    [Fact]
    public void A_large_file_with_one_bad_field_is_read()
    {
        var padding = new string('p', 64 * 1024);
        Write($$"""{ "version": 1, "note": "{{padding}}", "window": { "theme": "mauve", "hideOnBlur": false } }""");
        var store = new SettingsStore(_dir);
        var s = store.Load();
        Assert.False(s.Window.HideOnBlur);
        Assert.Single(store.SettingsProblems);
    }

    [Fact]
    public void A_large_value_in_a_known_field_stays_short_in_the_warning()
    {
        Write($$"""{ "version": 1, "window": { "backdrop": "{{new string('z', 64 * 1024)}}" } }""");
        var store = new SettingsStore(_dir);
        store.Load();
        Assert.True(Assert.Single(store.SettingsProblems).Length < 300);
    }

    [Fact]
    public void Very_deep_nesting_is_a_broken_file_not_a_crash()
    {
        Write(new string('[', 5000) + new string(']', 5000));
        var store = new SettingsStore(_dir);
        Assert.Equal(ThemeChoice.System, store.Load().Window.Theme);
        Assert.NotNull(store.SettingsError);

        Write("{ \"version\":1, \"window\": { \"fontSize\": " + new string('[', 40) + new string(']', 40) + " } }"); // deep, but inside the limit
        var store2 = new SettingsStore(_dir);
        Assert.Null(store2.Load().Window.FontSize);
        Assert.Single(store2.SettingsProblems);
    }

    [Fact]
    public void Invalid_utf8_inside_a_string_is_replaced_and_elsewhere_is_a_broken_file()
    {
        Directory.CreateDirectory(_dir);
        var inString = Encoding.UTF8.GetBytes("{ \"version\":1, \"window\": { \"accent\": \"ab").Concat(new byte[] { 0xFF, 0xFE }).Concat(Encoding.UTF8.GetBytes("\", \"hideOnBlur\": false } }")).ToArray();
        File.WriteAllBytes(SettingsPath, inString);
        var store = new SettingsStore(_dir);
        Assert.False(store.Load().Window.HideOnBlur);
        Assert.Null(store.SettingsError);

        var outside = Encoding.UTF8.GetBytes("{ \"version\":1, \"window\": ").Concat(new byte[] { 0xFF, 0xFE }).Concat(Encoding.UTF8.GetBytes("{} }")).ToArray();
        File.WriteAllBytes(SettingsPath, outside);
        var store2 = new SettingsStore(_dir);
        store2.Load();
        Assert.NotNull(store2.SettingsError);
    }

    // ---- live reload -----------------------------------------------------------------------------

    public static IEnumerable<object[]> NumericLimits => SettingsRanges.All.Select(pair =>
        new object[] { pair.Key, pair.Value.Min, pair.Value.Max });

    [Theory]
    [MemberData(nameof(NumericLimits))]
    public void Numeric_limits_agree_for_reading_and_normalizing(string key, double min, double max)
    {
        var parts = key.Split('.');
        var name = char.ToLowerInvariant(parts[1][0]) + parts[1][1..];
        var path = parts[0] == "PanelAnchor" ? "window.anchor." + name
            : (parts[0] == "WindowSettings" ? "window." : "chat.") + name;
        foreach (var given in new[] { min, max, min - 1, max + 1 })
        {
            var root = new JsonObject { ["version"] = 1, ["window"] = new JsonObject { ["minWidth"] = 200 } };
            SetPath(root, path, JsonValue.Create(given));
            Write(root.ToJsonString());
            var store = new SettingsStore(_dir);
            var loaded = store.TryRead()!;
            var section = parts[0] == "PanelAnchor" ? (object)loaded.Window.Anchor
                : parts[0] == "WindowSettings" ? loaded.Window : loaded.Chat;
            var prop = section.GetType().GetProperty(parts[1])!;
            Assert.Equal(Math.Clamp(given, min, max), Convert.ToDouble(prop.GetValue(section)));
            prop.SetValue(section, Convert.ChangeType(given, Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType));
            SettingsStore.Normalize(loaded);
            Assert.Equal(Math.Clamp(given, min, max), Convert.ToDouble(prop.GetValue(section)));
            Assert.Equal(given < min || given > max ? 1 : 0, store.SettingsProblems.Count);
        }
    }

    [Fact]
    public void Numeric_controls_and_defaults_agree_with_the_shared_table()
    {
        var fresh = new HotlineSettings();
        foreach (var (key, range) in SettingsRanges.All)
        {
            var changed = new HotlineSettings();
            var parts = key.Split('.');
            var section = parts[0] == "PanelAnchor" ? (object)changed.Window.Anchor
                : parts[0] == "WindowSettings" ? changed.Window : changed.Chat;
            var prop = section.GetType().GetProperty(parts[1])!;
            Assert.Equal(range.Default, prop.GetValue(section) is { } value ? Convert.ToDouble(value) : (double?)null);
            prop.SetValue(section, Convert.ChangeType(range.Max, Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType));
            var controls = SettingsSchema.Items.OfType<NumberItem>().Where(i => i.Get(fresh) != i.Get(changed)).ToList();
            if (key is "ChatSettings.HistoryListSize" or "ChatSettings.ThinkingDelayMs" or "ChatSettings.CliIdleMinutes") Assert.Empty(controls); // file-only settings
            else
            {
                var control = Assert.Single(controls);
                var unset = key is "WindowSettings.Width" or "WindowSettings.ChatWidth" or "WindowSettings.ChatHeight";
                Assert.Equal(unset || range.ZeroToo ? 0 : range.Min, control.Min);
                Assert.Equal(range.Max, control.Max);
            }
        }
    }

    [Fact]
    public void Numeric_normalization_preserves_the_existing_nonfinite_rules()
    {
        foreach (var (key, range) in SettingsRanges.All)
        foreach (var given in new[] { double.NegativeInfinity, double.PositiveInfinity, double.NaN })
        {
            var settings = new HotlineSettings();
            var parts = key.Split('.');
            var section = parts[0] == "PanelAnchor" ? (object)settings.Window.Anchor
                : parts[0] == "WindowSettings" ? settings.Window : settings.Chat;
            var prop = section.GetType().GetProperty(parts[1])!;
            if (prop.PropertyType != typeof(double)) continue;
            prop.SetValue(section, given);
            SettingsStore.Normalize(settings);
            var expected = parts[0] == "PanelAnchor" || range.ZeroToo ? range.Default!.Value
                : range.ClampFinite(given);
            Assert.Equal(expected, (double)prop.GetValue(section)!);
        }
    }

    [Fact]
    public void A_half_saved_file_keeps_the_settings_in_force_and_is_reported_once_per_state()
    {
        var store = new SettingsStore(_dir);
        var s = store.Load();
        s.Window.Theme = ThemeChoice.Dark;
        store.Save(s);
        Assert.NotNull(store.TryRead());
        Assert.Equal("", ConfigProblems.Key(store.SettingsError, store.SettingsProblems));

        Write("{ \"version\":1, \"window\": { \"theme\": ");
        Assert.Null(store.TryRead());
        var first = ConfigProblems.Key(store.SettingsError, store.SettingsProblems);
        Assert.NotEqual("", first);
        Assert.Null(store.TryRead());
        Assert.Equal(first, ConfigProblems.Key(store.SettingsError, store.SettingsProblems)); // the same state: no second notice

        Write("""{ "version": 1, "window": { "theme": "light" } }""");
        Assert.Equal(ThemeChoice.Light, store.TryRead()!.Window.Theme);
        Assert.Equal("", ConfigProblems.Key(store.SettingsError, store.SettingsProblems)); // fixed: the notice goes
    }

    [Fact]
    public void A_live_edit_with_one_bad_field_applies_the_rest_and_reports_it()
    {
        var store = new SettingsStore(_dir);
        store.Load();
        Write("""{ "version": 1, "window": { "backdrop": "glass", "theme": "dark" } }""");
        var live = store.TryRead();
        Assert.NotNull(live);
        Assert.Equal(ThemeChoice.Dark, live.Window.Theme);
        Assert.Equal(BackdropKind.AcrylicThin, live.Window.Backdrop);
        Assert.Contains("window.backdrop", Assert.Single(store.SettingsProblems));
    }

    // ---- saving over a damaged file --------------------------------------------------------------

    [Fact]
    public void Saving_after_a_lenient_read_writes_a_valid_file_and_keeps_the_damaged_one()
    {
        var damaged = """{ "version": 1, "window": { "backdrop": "glass", "theme": "dark" } } // mine""";
        Write(damaged);
        var store = new SettingsStore(_dir);
        var settings = store.Load();
        var service = new SettingsService(store, settings, new FileLog(Path.Combine(_dir, "log.txt")));

        service.Update(s => s.Window.Theme = ThemeChoice.Light);

        var copy = Assert.Single(SettingsTestFiles.Backups(_dir, "settings.json"));
        Assert.Equal(damaged, File.ReadAllText(copy));
        var again = new SettingsStore(_dir);
        Assert.Equal(ThemeChoice.Light, again.Load().Window.Theme);
        Assert.Single(again.SettingsProblems);
        Assert.Single(service.Problems); // an unrelated edit preserves the invalid backdrop as written
    }

    [Fact]
    public void Saving_after_a_syntax_error_keeps_a_copy_of_the_broken_file()
    {
        Write("{ not json");
        var store = new SettingsStore(_dir);
        var settings = store.Load();
        var service = new SettingsService(store, settings, new FileLog(Path.Combine(_dir, "log.txt")));
        service.Update(s => s.Window.Theme = ThemeChoice.Light);
        Assert.Equal("{ not json", File.ReadAllText(Assert.Single(SettingsTestFiles.Backups(_dir, "settings.json"))));
        Assert.Equal(ThemeChoice.Light, new SettingsStore(_dir).Load().Window.Theme);
    }

    [Fact]
    public void A_file_with_ignored_values_is_not_rewritten_at_start_for_new_options()
    {
        Write("""{ "version": 1, "window": { "backdrop": "glass" } }""");
        new SettingsStore(_dir).Load();
        Assert.Equal("""{ "version": 1, "window": { "backdrop": "glass" } }""", File.ReadAllText(SettingsPath));
        Assert.Empty(Directory.GetFiles(_dir, "*.bak"));
    }

    // ---- connection files ------------------------------------------------------------------------

    [Theory]
    [InlineData("maxTokens", "\"lots\"")]
    [InlineData("maxTokens", "99999999999")]
    [InlineData("temperature", "\"warm\"")]
    [InlineData("keepCliSessions", "\"no\"")]
    [InlineData("tools", "\"everything\"")]
    [InlineData("approveAllTools", "\"true\"")]
    [InlineData("approveAllTools", "1")]
    [InlineData("args", "\"--a --b\"")]
    [InlineData("args", "[1, 2]")]
    [InlineData("images", "\"yes\"")]
    [InlineData("endpoint", "5")]
    [InlineData("continueIn", "\"all\"")]
    [InlineData("continueIn", "{}")]
    public void One_bad_connection_field_keeps_its_default_and_the_rest_of_the_file_applies(string key, string json)
    {
        WriteConn("c1", $$"""{ "version": 1, "type": "anthropic", "name": "Mine", "model": "opus", "{{key}}": {{json}} }""");
        var store = new SettingsStore(_dir);
        var c = Assert.Single(store.Load().Chat.Connections);
        var problem = Assert.Single(store.SettingsProblems);
        Assert.Contains("connections/c1.json", problem);
        Assert.Contains(key, problem);
        Assert.Equal(BackendType.Anthropic, c.Type);
        Assert.Equal("opus", c.Model);
        var fresh = new ConnectionProfile();
        Assert.False(c.ApproveAllTools);
        Assert.Equal(ToolMode.ChatOnly, c.Tools);
        Assert.Equal(fresh.KeepCliSessions, c.KeepCliSessions);
        Assert.Null(c.MaxTokens);
        Assert.Null(c.Args);
        Assert.Equal("Mine", c.Name);
    }

    [Theory]
    [InlineData("""[{"kind":"web","name":"A","url":"http://a"},{"kind":"ftp","name":"B"},{"kind":"web"},"x",{"kind":"app","name":"C","command":5}]""")]
    public void A_broken_continue_in_target_is_skipped_with_a_warning_and_the_others_stay(string list)
    {
        Write($$"""{ "version": 1, "chat": { "continueIn": {{list}} } }""");
        var store = new SettingsStore(_dir);
        var targets = store.Load().Chat.ContinueIn;
        Assert.Equal(["A"], targets!.Select(t => t.Name));
        Assert.Equal(4, store.SettingsProblems.Count);
        Assert.All(store.SettingsProblems, p => Assert.Contains("chat.continueIn[", p));
    }

    [Fact]
    public void A_temperature_outside_its_limits_is_reported_and_pulled_in()
    {
        WriteConn("c1", """{ "version": 1, "type": "local", "temperature": 99 }""");
        var store = new SettingsStore(_dir);
        Assert.Equal(2, Assert.Single(store.Load().Chat.Connections).Temperature);
        Assert.Contains("temperature", Assert.Single(store.SettingsProblems));
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("5")]
    [InlineData("null")]
    [InlineData("{}")]
    public void An_unknown_connection_type_lists_the_file_as_broken_and_never_guesses(string type)
    {
        var text = $$"""{ "version": 1, "type": {{(type is "nope" ? "\"nope\"" : type)}}, "name": "X" }""";
        WriteConn("odd", text);
        var store = new SettingsStore(_dir);
        var s = store.Load();
        Assert.Empty(s.Chat.Connections);
        Assert.Single(store.BrokenConnectionFiles);
        Assert.Contains("connections/odd.json", Assert.Single(store.SettingsProblems));
        store.Save(s);
        Assert.Equal(text, File.ReadAllText(Conn("odd"))); // never overwritten
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{ \"type\": ")]
    public void An_unparsable_connection_file_is_broken_reported_with_its_name_and_left_alone(string text)
    {
        WriteConn("bad", text);
        WriteConn("good", """{ "version": 1, "type": "local", "name": "Good" }""");
        var store = new SettingsStore(_dir);
        var s = store.Load();
        Assert.Equal("good", Assert.Single(s.Chat.Connections).Id);
        Assert.Equal(Conn("bad"), Assert.Single(store.BrokenConnectionFiles));
        Assert.Contains("connections/bad.json", Assert.Single(store.SettingsProblems));
        store.Save(s);
        Assert.Equal(text, File.ReadAllText(Conn("bad")));
    }

    [Fact]
    public void File_names_determine_ids_even_when_unknown_id_keys_match()
    {
        WriteConn("a", """{ "version": 1, "id": "same", "type": "local" }""");
        WriteConn("b", """{ "version": 1, "id": "same", "type": "local" }""");
        var store = new SettingsStore(_dir);
        Assert.Equal(["a", "b"], store.Load().Chat.Connections.Select(p => p.Id));
        Assert.Empty(store.SettingsProblems);
    }

    [Fact]
    public void A_connection_file_with_an_ignored_value_is_copied_before_a_save_rewrites_it()
    {
        var text = """{ "version": 1, "type": "local", "name": "Mine", "maxTokens": "lots" }""";
        WriteConn("c1", text);
        var store = new SettingsStore(_dir);
        var s = store.Load();
        s.Chat.Connections[0].Name = "Renamed";
        store.Save(s);
        Assert.Contains("Renamed", File.ReadAllText(Conn("c1")));
        Assert.Equal(text, File.ReadAllText(Assert.Single(SettingsTestFiles.Backups(_dir, "c1.json"))));
    }

    [Fact]
    public void A_fixed_connection_file_clears_its_problems_on_the_next_live_read()
    {
        WriteConn("c1", """{ "version": 1, "type": "nope" }""");
        var store = new SettingsStore(_dir);
        store.Load();
        Assert.Single(store.SettingsProblems);
        WriteConn("c1", """{ "version": 1, "type": "local" }""");
        Assert.Single(store.TryRead()!.Chat.Connections);
        Assert.Empty(store.SettingsProblems);
    }


}
