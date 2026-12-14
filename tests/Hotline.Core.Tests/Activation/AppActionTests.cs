using System.Text.Json;
using Hotline.Core.Activation;

namespace Hotline.Core.Tests.Activation;

/// <summary>App Actions on Windows: Click to Do and other apps launch hotline-action://… with the selected content.</summary>
public sealed class AppActionTests
{
    private const string Windows = "MicrosoftWindows.Client.CBS_cw5n1h2txyewy";
    private static Dictionary<string, string> Inputs(params (string Key, string Value)[] pairs) => pairs.ToDictionary(p => p.Key, p => p.Value);

    [Fact]
    public void Link_text_has_its_own_label_and_preserves_existing_draft()
    {
        var action = AppActionRequest.Parse(new Uri("hotline-action://run/summarize?text=external"), null, null)!;
        Assert.Equal("From a link", action.TextAttachment()!.Name);
        Assert.Equal("existing draft", action.DraftAfter("existing draft"));
        Assert.Equal("/summarize", action.DraftAfter(""));
        Assert.False(action.FromWindows);
    }

    [Theory]
    [InlineData(ActivationKind.Protocol, true)]
    [InlineData(ActivationKind.ProtocolForResults, false)]
    public void Auto_send_requires_for_results_and_text_in_inputs(ActivationKind kind, bool textInInputs)
    {
        var request = new ActivationRequest(kind, new Uri("hotline-action://run/summarize?text=query"), false,
            textInInputs ? Inputs(("text", "input")) : Inputs(), Windows);
        Assert.False(ActivationPlanner.Plan(request).AppAction!.AutoSend);
    }

    [Fact]
    public void Ask_about_text_attaches_it_without_sending()
    {
        var a = AppActionRequest.Parse(new Uri("hotline-action://ask"), Inputs(("text", "Some selected text")), Windows);
        Assert.NotNull(a);
        Assert.Equal("Some selected text", a!.Text);
        Assert.Null(a.QuickAction);
        Assert.False(a.AutoSend);
    }

    [Fact]
    public void A_quick_action_from_windows_runs_at_once()
    {
        var a = AppActionRequest.Parse(new Uri("hotline-action://run/summarize"), Inputs(("text", "long text")), Windows, protocolForResults: true)!;
        Assert.Equal("summarize", a.QuickAction);
        Assert.True(a.FromWindows);
        Assert.True(a.AutoSend);
    }

    [Fact]
    public void Windows_quick_action_preserves_existing_draft()
    {
        var action = AppActionRequest.Parse(new Uri("hotline-action://run/summarize"), Inputs(("text", "selection")), Windows, protocolForResults: true)!;
        Assert.Equal("my unfinished paragraph", action.DraftAfter("my unfinished paragraph"));
        Assert.Equal("/summarize", action.DraftAfter(""));
    }

    [Fact]
    public void Other_callers_never_auto_send() // any app can launch a URI; it mustn't spend the user's AI on its own
    {
        Assert.False(AppActionRequest.Parse(new Uri("hotline-action://run/summarize"), Inputs(("text", "x")), "Contoso.App_abc123")!.AutoSend);
        Assert.False(AppActionRequest.Parse(new Uri("hotline-action://run/summarize?text=x"), null, null)!.AutoSend);
    }

    [Fact]
    public void A_plain_launch_can_pass_text_in_the_query() =>
        Assert.Equal("hello world", AppActionRequest.Parse(new Uri("hotline-action://ask?text=hello%20world"), null, null)!.Text);

    [Fact]
    public void Images_must_be_local_png_or_jpeg_files()
    {
        Assert.Equal(@"C:\Users\me\Pictures\shot.png", AppActionRequest.Parse(new Uri("hotline-action://ask"), Inputs(("image", @"C:\Users\me\Pictures\shot.png")), Windows)!.ImagePath);
        Assert.Null(AppActionRequest.Parse(new Uri("hotline-action://ask"), Inputs(("image", @"\\server\share\x.png")), Windows));
        Assert.Null(AppActionRequest.Parse(new Uri("hotline-action://ask"), Inputs(("image", @"C:\x.exe")), Windows));
        Assert.Null(AppActionRequest.Parse(new Uri("hotline-action://ask"), Inputs(("image", "relative.png")), Windows));
    }

    [Theory]
    [InlineData("//attacker.com/share/a.png")]
    [InlineData(@"\/attacker.com/share/a.png")]
    [InlineData(@"\\?\UNC\attacker.com\share\a.png")]
    [InlineData(@"\\.\pipe\x")]
    public void Network_and_device_image_paths_are_refused(string path) =>
        Assert.Null(AppActionRequest.Parse(new Uri("hotline-action://ask"), Inputs(("image", path)), Windows));

    [Fact]
    public void An_image_in_the_link_itself_is_never_opened() // any web page can write a link; only Windows' own inputs carry images
    {
        Assert.Null(AppActionRequest.Parse(new Uri("hotline-action://ask?image=C%3A%5CUsers%5Cme%5Csecret.png"), null, Windows));
        Assert.Null(AppActionRequest.Parse(new Uri("hotline-action://ask?image=C%3A%5Cx.png"), null, null));
        Assert.Null(AppActionRequest.Parse(new Uri("hotline-action://ask?image=C%3A%5Cx.png"), Inputs(), Windows));
    }

    [Fact]
    public void An_image_input_from_another_app_is_ignored() =>
        Assert.Null(AppActionRequest.Parse(new Uri("hotline-action://ask"), Inputs(("image", @"C:\Users\me\shot.png")), "Contoso.App_abc123"));

    [Theory]
    [InlineData("hotline-action://run/..%2Fevil")]
    [InlineData("hotline-action://run/")]
    [InlineData("hotline-action://unknown")]
    [InlineData("hotline://ask")]
    public void Unknown_or_unsafe_launches_are_ignored(string uri) =>
        Assert.Null(AppActionRequest.Parse(new Uri(uri), Inputs(("text", "x")), Windows));

    [Fact]
    public void Nothing_to_work_on_is_ignored() => Assert.Null(AppActionRequest.Parse(new Uri("hotline-action://ask"), Inputs(), Windows));

    [Fact]
    public void App_action_inputs_with_keys_that_differ_only_by_case_do_not_throw()
    {
        var inputs = new Dictionary<string, string> { ["text"] = "one", ["Text"] = "two" };
        var request = AppActionRequest.Parse(new Uri("hotline-action://ask"), inputs, null);
        Assert.NotNull(request);
        Assert.NotNull(request.Text);
    }

    [Fact]
    public void Image_path_check_never_throws_for_a_drive_that_is_not_there()
    {
        var unused = Enumerable.Range('A', 26).Select(c => (char)c).First(c => !Directory.Exists(c + @":\"));
        _ = AppActionRequest.IsSafeLocalImagePath(unused + @":\pic.png"); // an unmounted drive: not a crash
    }

    [Fact]
    public void Action_links_read_plus_as_a_space_and_percent_escapes()
    {
        var request = AppActionRequest.Parse(new Uri("hotline-action://ask?text=a+b%20c"), null, null);
        Assert.Equal("a b c", request!.Text);
    }

    [Fact]
    public void Very_long_text_is_cut() =>
        Assert.True(AppActionRequest.Parse(new Uri("hotline-action://ask"), Inputs(("text", new string('a', 200_000))), Windows)!.Text!.Length <= AppActionRequest.MaxTextChars);

    [Fact]
    public void The_planner_routes_app_actions()
    {
        var request = new ActivationRequest(ActivationKind.ProtocolForResults, new Uri("hotline-action://run/summarize"), false,
            Inputs(("text", "hi")), Windows);
        var plan = ActivationPlanner.Plan(request);
        Assert.Equal("hi", plan.AppAction!.Text);
        Assert.True(plan.AppAction.AutoSend);
        Assert.False(plan.ShowPopup); // the action shows it, with the content attached
    }

    [Fact]
    public void The_packaged_action_definitions_match_what_hotline_handles()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Hotline.App", "Public", "actions.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        Assert.Equal(3, root.GetProperty("version").GetInt32());
        foreach (var action in root.GetProperty("actions").EnumerateArray())
        {
            Assert.Equal(["*"], action.GetProperty("allowedAppInvokers").EnumerateArray().Select(e => e.GetString()));
            var invocation = action.GetProperty("invocation");
            Assert.Equal("Uri", invocation.GetProperty("type").GetString());
            var uri = new Uri(invocation.GetProperty("uri").GetString()!);
            var inputs = invocation.GetProperty("inputData").EnumerateObject().ToDictionary(p => p.Name, _ => "C:\\x.png");
            Assert.NotNull(AppActionRequest.Parse(uri, inputs, Windows)); // every declared action parses
        }
    }

    /// <summary>The properties Windows' action entities really have (Windows.AI.Actions, checked on build 26300): a reference
    /// to anything else makes Windows drop the definition, and Click to Do then offers nothing from Hotline.</summary>
    private static readonly Dictionary<string, string[]> EntityProperties = new()
    {
        ["Text"] = ["Text", "TextFormat"],
        ["Photo"] = ["FullPath"],
        ["File"] = ["FullPath"],
        ["Document"] = ["FullPath"],
    };

    [Fact]
    public void Every_input_reference_in_the_action_definitions_names_a_property_the_entity_has()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Hotline.App", "Public", "actions.json");
        var text = File.ReadAllText(path);
        using var doc = JsonDocument.Parse(text);
        foreach (var action in doc.RootElement.GetProperty("actions").EnumerateArray())
        {
            var kinds = action.GetProperty("inputs").EnumerateArray()
                .ToDictionary(i => i.GetProperty("name").GetString()!, i => i.GetProperty("kind").GetString()!);
            var id = action.GetProperty("id").GetString();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(action.GetRawText(), @"\$\{(\w+)\.(\w+)\}"))
            {
                var (input, property) = (m.Groups[1].Value, m.Groups[2].Value);
                Assert.True(kinds.TryGetValue(input, out var kind), $"{id}: ${{{input}}} is not one of its inputs");
                Assert.Contains(property, EntityProperties[kind]); // e.g. a Photo has FullPath, not Path
            }
        }
    }
}
