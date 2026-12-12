using Hotline.Core.Chat;
using Hotline.Core.Backends;
using Hotline.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Hotline.App.Settings;

internal sealed class ConnectionForm(SettingsPageContext context, ConnectionCommands commands, ModelCatalog models,
    PromptLibrary prompts, ContinueInEditor continueIn)
{
    private readonly ConnectionPermissions _permissions = new(context, commands);
    private readonly ConnectionModelFields _modelFields = new(context, models);

    internal void Build(StackPanel host, ConnectionProfile p)
    {
        host.Children.Clear();
        var info = ConnectionTypes.Of(p.Type);
        host.Children.Add(new TextBlock { Text = info.Description, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) });

        Task Save(Action<ConnectionProfile> change) => commands.SaveAsync(p, change);

        TextBox Text(string? value, string placeholder, Action<string?> set)
        {
            var box = new TextBox { Text = value ?? "", PlaceholderText = placeholder, Width = 360 };
            box.LostFocus += async (_, _) =>
            {
                var v = string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim();
                if (v != (string.IsNullOrWhiteSpace(value) ? null : value)) { value = v; await Save(_ => set(v)); }
            };
            return box;
        }

        host.Children.Add(context.Card(Strings.Conn_Name, null, Text(p.Name, info.DefaultName, v => p.Name = v ?? info.DefaultName)));
        if (info.Has(ConnectionField.Endpoint))
            host.Children.Add(context.Card(Strings.Conn_Endpoint, Strings.Conn_Endpoint_Desc, Text(p.Endpoint, info.DefaultEndpoint ?? "", v => p.Endpoint = v)));
        if (info.Has(ConnectionField.ApiKey))
            host.Children.Add(context.Card(Strings.Conn_ApiKey, Strings.Conn_ApiKey_Desc, ApiKeyField(p, info.ApiKeyOptional)));
        if (info.Has(ConnectionField.CliPath))
            host.Children.Add(context.Card(Strings.Conn_ProgramPath, Strings.Conn_ProgramPath_Desc, Text(p.CliPath, Strings.Conn_AutoDetect, v => p.CliPath = v)));
        if (info.Has(ConnectionField.Agent))
            host.Children.Add(context.Card(Strings.Conn_AgyAgent, Strings.Conn_AgyAgent_Desc, Text(p.Agent, "hotline", v => p.Agent = v)));
        if (ConnectionTypes.IsCli(p.Type))
            AddHistoryFields(host, p, Save);
        if (info.Has(ConnectionField.ExtraArgs))
        {
            host.Children.Add(context.Card(Strings.Conn_ExtraArgs, Strings.Conn_ExtraArgs_Desc, Text(CliArguments.Join(p.ExtraArgs), "", v => p.ExtraArgs = CliArguments.SplitExtra(v).ToList())));
            // Advanced: replaces the mode's flags (the protocol flags are always added; dangerous ones never come from here).
            host.Children.Add(context.Card(Strings.Conn_LaunchArgs, Strings.Conn_LaunchArgs_Desc, Text(p.Args is null ? null : CliArguments.Join(p.Args), Strings.Conn_LaunchArgs_Default,
                v => p.Args = string.IsNullOrWhiteSpace(v) ? null : CliArguments.Split(v).ToList())));
        }

        if (info.Has(ConnectionField.Tools) && !info.Has(ConnectionField.CliPath))
        {
            // API connections: Hotline's own MCP tools (Settings › Tools), approved in the panel.
            var apiMode = new ComboBox { MinWidth = 280 };
            apiMode.Items.Add(new ComboBoxItem { Content = Strings.Conn_ChatOnly, Tag = ToolMode.ChatOnly });
            apiMode.Items.Add(new ComboBoxItem { Content = Strings.Conn_UseHotlineTools, Tag = ToolMode.Inherit });
            apiMode.SelectedIndex = p.Tools == ToolMode.Inherit ? 1 : 0;
            apiMode.SelectionChanged += async (_, _) =>
            {
                if (apiMode.SelectedItem is ComboBoxItem { Tag: ToolMode m }) await Save(x => x.Tools = m);
            };
            host.Children.Add(context.Card(Strings.Conn_ToolUse, Strings.Conn_ToolUse_ApiDesc, apiMode));
        }
        else if (info.Has(ConnectionField.Tools))
        {
            var mode = new ComboBox { MinWidth = 280 };
            mode.Items.Add(new ComboBoxItem { Content = Strings.Conn_ChatOnlyCli, Tag = ToolMode.ChatOnly });
            mode.Items.Add(new ComboBoxItem { Content = Strings.Conn_UseOwnTools, Tag = ToolMode.Inherit });
            mode.SelectedIndex = p.Tools == ToolMode.Inherit ? 1 : 0;
            var folder = Text(p.WorkingDirectory, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), v => p.WorkingDirectory = v);
            folder.IsEnabled = p.Tools == ToolMode.Inherit;
            var browse = new Button { Content = Strings.Common_Browse, IsEnabled = folder.IsEnabled };
            browse.Click += async (_, _) =>
            {
                try
                {
                    var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                    picker.FileTypeFilter.Add("*");
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, context.WindowHandle);
                    if (await picker.PickSingleFolderAsync() is { } chosen) { folder.Text = chosen.Path; await Save(x => x.WorkingDirectory = chosen.Path); }
                }
                catch (Exception ex) { context.Fail("choosing the working folder failed", ex); }
            };
            mode.SelectionChanged += async (_, _) =>
            {
                if (mode.SelectedItem is not ComboBoxItem { Tag: ToolMode m }) return;
                folder.IsEnabled = browse.IsEnabled = m == ToolMode.Inherit;
                await Save(x => x.Tools = m);
                Build(host, p);
            };
            host.Children.Add(context.Card(Strings.Conn_ToolUse, Strings.Conn_ToolUse_CliDesc, mode));
            host.Children.Add(context.Card(Strings.Conn_WorkingFolder, Strings.Conn_WorkingFolder_Desc,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { folder, browse } }));
            if (p.Type == BackendType.Antigravity) _permissions.AddAgyPermissions(host, p);
            _permissions.AddApproveAll(host, p, Save);
        }

        if (p.Type == BackendType.Anthropic)
        {
            var fallback = new ToggleSwitch { IsOn = p.RefusalFallback, OnContent = "", OffContent = "", MinWidth = 0 };
            fallback.Toggled += async (_, _) => await Save(x => x.RefusalFallback = fallback.IsOn);
            host.Children.Add(context.Card(Strings.Conn_RefusalFallback, Strings.Conn_RefusalFallback_Desc, fallback));
        }

        if (info.Has(ConnectionField.ApiKey))
        {
            var images = new ToggleSwitch { IsOn = ConnectionTypes.TakesImages(p), OnContent = "", OffContent = "", MinWidth = 0 };
            images.Toggled += async (_, _) =>
                await Save(x => x.Images = images.IsOn == info.ImagesByDefault ? null : images.IsOn); // default stays unset in the file
            host.Children.Add(context.Card(Strings.Conn_Images, Strings.Conn_Images_Desc, images));
        }

        host.Children.Add(context.Card(Strings.Conn_SystemPrompt, null, PromptField(p, Save)));
        host.Children.Add(continueIn.BuildForConnection(p, Save));
        if (info.Has(ConnectionField.MaxTokens))
            host.Children.Add(context.Card(Strings.Conn_MaxTokens, Strings.Conn_MaxTokens_Desc,
                OptionalNumber(p.MaxTokens, 1, 1_000_000, 1024, Strings.Conn_ModelDefault, v => Save(x => x.MaxTokens = v is { } n ? (int)Math.Round(n) : null), () => p.MaxTokens)));
        if (info.Has(ConnectionField.Temperature))
            host.Children.Add(context.Card(Strings.Conn_Temperature, Strings.Conn_Temperature_Desc,
                OptionalNumber(p.Temperature, 0, 2, 0.1, Strings.Conn_ModelDefault, v => Save(x => x.Temperature = v is { } t ? Math.Round(t, 2) : null), () => p.Temperature)));

        _modelFields.AddTo(host, p, info, Save);
    }

    private PasswordBox ApiKeyField(ConnectionProfile p, bool optional)
    {
        var saved = context.Secrets.Get(SecretKeys.ApiKey(p.Id)) is not null;
        var keyBox = new PasswordBox
        {
            Width = 360,
            PlaceholderText = saved ? Strings.Conn_KeySaved : optional ? Strings.Conn_Optional : Strings.Conn_Required,
        };
        keyBox.LostFocus += async (_, _) =>
        {
            if (keyBox.Password.Length == 0) return;
            try { context.Secrets.Set(SecretKeys.ApiKey(p.Id), keyBox.Password.Trim()); }
            catch (Exception) { keyBox.Header = Strings.Conn_KeySaveFailed; return; }
            keyBox.Password = "";
            keyBox.PlaceholderText = Strings.Conn_KeySaved;
            try { await commands.InvalidateAsync(p.Id); }
            catch (Exception ex) { context.Fail("refreshing the connection failed", ex); }
        };
        return keyBox;
    }

    private void AddHistoryFields(StackPanel host, ConnectionProfile p, Func<Action<ConnectionProfile>, Task> save)
    {
        // Chats live in the CLI's own history (resumable there and from Recent chats); Hotline can keep them too.
        var cliName = ConnectionTypes.Of(p.Type).DisplayName;
        var keep = new ToggleSwitch { IsOn = p.KeepCliSessions, OnContent = "", OffContent = "", MinWidth = 0 };
        var alsoHotline = new ToggleSwitch { IsOn = p.KeepInHotline || !p.KeepCliSessions, OnContent = "", OffContent = "", MinWidth = 0, IsEnabled = p.KeepCliSessions };
        var updating = false;
        keep.Toggled += async (_, _) =>
        {
            updating = true;
            alsoHotline.IsEnabled = keep.IsOn;
            alsoHotline.IsOn = !keep.IsOn || p.KeepInHotline; // the CLI not keeping it means Hotline does
            updating = false;
            await save(x => x.KeepCliSessions = keep.IsOn);
        };
        alsoHotline.Toggled += async (_, _) => { if (!updating && keep.IsOn) await save(x => x.KeepInHotline = alsoHotline.IsOn); };
        host.Children.Add(context.Card(L.F(Strings.Conn_KeepCli, cliName), Strings.Conn_KeepCli_Desc, keep));
        host.Children.Add(context.Card(Strings.Conn_KeepInHotline, Strings.Conn_KeepInHotline_Desc, alsoHotline));
    }

    private ComboBox PromptField(ConnectionProfile p, Func<Action<ConnectionProfile>, Task> save)
    {
        var prompt = new ComboBox { MinWidth = 220 };
        prompt.Items.Add(new ComboBoxItem { Content = L.F(Strings.Conn_DefaultPrompt, context.Settings.Current.Chat.DefaultPrompt), Tag = "" });
        foreach (var name in prompts.List()) prompt.Items.Add(new ComboBoxItem { Content = name, Tag = name });
        prompt.SelectedItem = prompt.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == (p.Prompt ?? "")) ?? prompt.Items[0];
        prompt.SelectionChanged += async (_, _) =>
        {
            if (prompt.SelectedItem is ComboBoxItem { Tag: string name }) await save(x => x.Prompt = name.Length == 0 ? null : name);
        };
        return prompt;
    }

    /// <summary>A number setting that can be left empty (= the model's default).</summary>
    private NumberBox OptionalNumber(double? value, double min, double max, double step, string placeholder, Func<double?, Task> set, Func<double?> kept)
    {
        var box = new NumberBox
        {
            Value = value ?? double.NaN, Minimum = min, Maximum = max, SmallChange = step, LargeChange = step * 10,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden, PlaceholderText = placeholder, MinWidth = 160,
            ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
        };
        box.ValueChanged += async (_, e) =>
        {
            try
            {
                await set(double.IsNaN(e.NewValue) ? null : e.NewValue);
                // Saving normalises (a temperature of 5 is kept as 2): show what was kept, not what was typed.
                var now = kept() ?? double.NaN;
                if (!(double.IsNaN(now) && double.IsNaN(box.Value)) && now != box.Value) box.Value = now;
            }
            catch (Exception ex) { context.Fail("saving the connection failed", ex); }
        };
        return box;
    }
}
