using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hotline.App.Chat;

/// <summary>Bottom-bar pickers: provider (connection), model and effort, plus the system-prompt menu.</summary>
internal sealed class ProviderBar(
    PopupWindow popup, SettingsService settings, ChatController chat, Func<string, ValueTask> invalidate, ModelCatalog models,
    PromptLibrary prompts, Action<string, InfoBarSeverity> notify, FileLog log)
{
    /// <summary>The first entry of the model and effort pickers; known by its place (see <see cref="ModelSelection"/>).</summary>
    private static string DefaultLabel => Strings.Common_Default;

    /// <summary>Selects the entry showing <paramref name="text"/> after the default one, or the default (index 0) for null.</summary>
    private static void SelectAfterDefault(ComboBox box, string? text)
    {
        var index = text is null ? -1 : box.Items.Skip(1).Cast<object>().ToList().FindIndex(i => i as string == text);
        box.SelectedIndex = index < 0 ? 0 : index + 1;
    }

    /// <summary>Effort picker: shown (translated) label → effort level.</summary>
    private readonly Dictionary<string, string> _effortByLabel = [];
    private readonly Dictionary<string, IReadOnlyList<ModelInfo>> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _providerIds = [];

    private IReadOnlyList<ModelFamily> Families(ConnectionProfile? profile) =>
        profile is not null && _loaded.TryGetValue(profile.Id, out var list) ? ModelFamilies.Group(list) : [];

    /// <summary>Model picker: clean family names ("Gemini 3.8 Flash"); the effort picker picks the variant.</summary>
    private void FillModels(ConnectionProfile? profile)
    {
        var families = Families(profile);
        popup.ModelBox.Items.Clear();
        popup.ModelBox.Items.Add(DefaultLabel);
        foreach (var f in families) popup.ModelBox.Items.Add(f.Name);
        var located = ModelFamilies.Locate(families, profile?.Model);
        if (!string.IsNullOrWhiteSpace(profile?.Model) && located is null) popup.ModelBox.Items.Add(profile.Model); // typed id
        SelectAfterDefault(popup.ModelBox, string.IsNullOrWhiteSpace(profile?.Model) ? null : located?.Family.Name ?? profile.Model);
    }

    /// <summary>
    /// Effort picker: the same low / medium / high for every model. agy encodes the level in the model id and not
    /// every model has every level, so a choice maps to the closest level that model has (ModelFamilies.Resolve).
    /// Models without levels (e.g. Claude through agy) leave the picker disabled.
    /// </summary>
    private void FillEffort(ConnectionProfile? profile)
    {
        popup.EffortBox.Items.Clear();
        if (profile is null) return;
        var info = ConnectionTypes.Of(profile.Type);
        var levels = info.EffortLevels;
        if (levels.Count == 0) return;
        var located = info.EffortInModelId ? ModelFamilies.Locate(Families(profile), profile.Model) : null;
        if (located is { } hit && !hit.Family.HasLevels)
        {
            popup.EffortBox.Items.Add(Strings.Effort_NA);
            popup.EffortBox.SelectedIndex = 0;
            return;
        }
        _effortByLabel.Clear();
        popup.EffortBox.Items.Add(DefaultLabel);
        foreach (var level in levels)
        {
            var label = L.Effort(level);
            _effortByLabel[label] = level;
            popup.EffortBox.Items.Add(label);
        }
        var current = located is { } h ? h.Level : profile.Effort;
        SelectAfterDefault(popup.EffortBox, current is { Length: > 0 } c && levels.Contains(c) ? L.Effort(c) : null);
    }

    private bool _updating;
    private bool _enabled = true;

    private ConnectionProfile? Current => settings.Current.Chat.Connections.FirstOrDefault(b => string.Equals(b.Id, chat.BackendId, StringComparison.OrdinalIgnoreCase));

    public void Initialize()
    {
        // The bar cuts long names off with "…": the tooltip shows the whole one.
        popup.ProviderBox.SelectionChanged += (_, _) => NameTip(popup.ProviderBox, Strings.Popup_Provider);
        popup.ModelBox.SelectionChanged += (_, _) => NameTip(popup.ModelBox, Strings.Popup_Model);
        popup.ProviderBox.SelectionChanged += (_, _) => { if (!_updating) OnProviderChanged(); };
        popup.ModelBox.SelectionChanged += (_, _) => { if (!_updating && popup.ModelBox.SelectedItem is string m) _ = SetModelAsync(m, popup.ModelBox.SelectedIndex == 0); };
        popup.ModelBox.DropDownOpened += (_, _) => _ = LoadModelsAsync();
        popup.EffortBox.SelectionChanged += (_, _) => { if (!_updating && popup.EffortBox.SelectedItem is string e) _ = SetEffortAsync(_effortByLabel.GetValueOrDefault(e, e), popup.EffortBox.SelectedIndex == 0); };
        popup.PromptMenu.Opening += (_, _) => BuildPromptMenu();
        // Never inside a layout pass: sizing the pickers from a size event fed back into that size (a layout cycle, which
        // stops WinUI drawing the window for good). Queued after layout, once per batch of events.
        popup.Root.SizeChanged += (_, _) => QueueLayout();
        popup.Toolbar.SizeChanged += (_, _) => QueueLayout();
        popup.ToolbarChanged += QueueLayout;
        popup.TopToolbar.SizeChanged += (_, _) => QueueLayout(); // the pickers may sit in the top row
        Refresh();
        _ = LoadModelsAsync(quiet: true); // preload so the dropdown is complete when first opened
    }

    /// <summary>Disabled while an answer streams: changing model/effort restarts the backend.</summary>
    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        popup.ProviderBox.IsEnabled = popup.ModelBox.IsEnabled = enabled;
        popup.EffortBox.IsEnabled = enabled && popup.EffortBox.Items.Count > 1;
    }

    public void Refresh()
    {
        _updating = true;
        try
        {
            // Plain string items (so the shrink-to-fit item template applies); label → connection id.
            popup.ProviderBox.Items.Clear();
            _providerIds.Clear();
            foreach (var p in settings.Current.Chat.Connections)
            {
                var label = p.Name;
                while (_providerIds.ContainsKey(label)) label += " ";
                _providerIds[label] = p.Id;
                popup.ProviderBox.Items.Add(label);
            }
            popup.ProviderBox.SelectedItem = _providerIds.FirstOrDefault(kv => string.Equals(kv.Value, chat.BackendId, StringComparison.OrdinalIgnoreCase)).Key;
            popup.ProviderBox.PlaceholderText = Strings.Bar_ChooseConnection; // first run: nothing chosen yet

            var current = Current;
            FillModels(current);
            FillEffort(current);
            ToolTipService.SetToolTip(popup.EffortBox, popup.ShortcutTip("effort", Strings.Bar_EffortTip));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(popup.EffortBox, Strings.Bar_EffortTip);
            SetEnabled(_enabled);
        }
        finally { _updating = false; }
        QueueLayout();
    }

    private void NameTip(ComboBox box, string what)
    {
        var text = box.SelectedItem is string s && s.Trim().Length > 0 ? $"{what}: {s.Trim()}" : what;
        ToolTipService.SetToolTip(box, popup.ShortcutTip(box == popup.ModelBox ? "model" : "provider", text));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, what); // the value is read separately, so the name is the kind of picker
    }

    /// <summary>
    /// Fits the button rows to the panel (left buttons that don't fit go into the "⋯" menu) and gives the pickers explicit
    /// widths from the space the buttons leave (see ToolbarPlan.PlanRow): the bar never reflows when a picker's text changes and
    /// no button gets pushed off the edge.
    /// </summary>
    private bool _layoutQueued;

    private void QueueLayout()
    {
        if (_layoutQueued) return;
        _layoutQueued = popup.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _layoutQueued = false;
            try
            {
                popup.Root.UpdateLayout(); // outside any layout pass: buttons just moved into a row have their widths
                Layout();
            }
            catch (Exception ex) { log.Error("laying out the button rows failed", ex); } // escaping a queued callback ends the process
        });
    }

    private void Layout()
    {
        // The room is the rows' container width (the panel minus its padding), never a row's own width: that one grows
        // with the pickers when the buttons don't fit, and sizing from it shrank them a little on every pass.
        var room = popup.Root.ActualWidth - popup.Root.Padding.Left - popup.Root.Padding.Right;
        if (room <= 0) return;
        // Widths are whole button widths (toolbar.json "span"); the pickers on the bar and their minimum are the plan's business
        // (ToolbarPlan.PlanRow, the same call the tests make): only the effort picker can have nothing to show.
        List<string> available = ["model", "provider"];
        if (popup.EffortBox.Items.Count > 0) available.Add("effort");
        var widths = popup.FitToolbar(room, available);
        Apply(popup.EffortBox, widths.GetValueOrDefault("effort"));
        Apply(popup.ModelBox, widths.GetValueOrDefault("model"));
        Apply(popup.ProviderBox, widths.GetValueOrDefault("provider"));

        static void Apply(ComboBox box, double width)
        {
            var visibility = width > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (box.Visibility != visibility) box.Visibility = visibility;
            var height = ToolbarPlan.Inner(ToolbarPlan.BaseHeight); // as tall as a button (one cell less the inset)
            if (box.Height != height) box.Height = height;
            if (width > 0 && box.Width != ToolbarPlan.Inner(width)) box.Width = ToolbarPlan.Inner(width); // the cell's width less its inset (the renderer set the margin); unchanged values never start another layout
        }
    }

    /// <summary>Switches to a connection and saves it as the default (also used by the first-run chooser).</summary>
    public void Select(string id)
    {
        chat.BackendId = id;
        settings.Update(s => s.Chat.DefaultBackend = id); // Changed → Refresh
        _ = LoadModelsAsync(quiet: true);
        log.Info($"provider switched to {id}");
    }

    private void OnProviderChanged()
    {
        if (popup.ProviderBox.SelectedItem is not string label || !_providerIds.TryGetValue(label, out var id) || string.Equals(id, chat.BackendId, StringComparison.OrdinalIgnoreCase)) return;
        if (settings.Current.Chat.Connections.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase)) is { } target && !BackendFactory.IsAvailable(target.Type))
        {
            notify(L.F(Strings.Bar_NotYet, target.Name), InfoBarSeverity.Informational);
            popup.DispatcherQueue.TryEnqueue(Refresh); // back to the current connection, after this SelectionChanged
            return;
        }
        Select(id);
    }

    /// <param name="defaultEntry">The picker's first entry ("Default") was picked.</param>
    private async Task SetModelAsync(string text, bool defaultEntry)
    {
        var profile = Current;
        if (profile is null) return;
        var (model, effort) = ModelSelection.ForModelPick(defaultEntry, text, Families(profile), profile.Model, profile.Effort,
            ConnectionTypes.Of(profile.Type).EffortInModelId);
        if (model == profile.Model && effort == profile.Effort) return;
        var (previousModel, previousEffort) = (profile.Model, profile.Effort);
        try
        {
            if (settings.Update(_ => { profile.Model = model; profile.Effort = effort; }) is { Count: > 0 } problems)
                throw new IOException(string.Join(" ", problems)); // not saved: handled below like any failure
            await invalidate(profile.Id);
            log.Info($"model for {profile.Id} = {model ?? "default"}");
        }
        catch (Exception ex)
        {
            // Called without anyone awaiting it: a failure must not vanish, and the picker must not show a model that was not kept.
            log.Error($"changing the model for {profile.Id} failed", ex);
            try { settings.Update(_ => { profile.Model = previousModel; profile.Effort = previousEffort; }); }
            catch (Exception undo) { log.Error("restoring the previous model failed", undo); }
            notify(L.F(Strings.Bar_ModelNotSaved, ex.Message), InfoBarSeverity.Warning);
            popup.DispatcherQueue.TryEnqueue(Refresh); // the picker shows the previous model again
        }
    }

    /// <param name="defaultEntry">The picker's first entry ("Default") was picked.</param>
    private async Task SetEffortAsync(string level, bool defaultEntry)
    {
        var profile = Current;
        if (profile is null) return;
        if (level == Strings.Effort_NA) return; // the placeholder item for models without effort levels
        var (previousModel, previousEffort) = (profile.Model, profile.Effort);
        try
        {
            if (ConnectionTypes.Of(profile.Type).EffortInModelId && ModelFamilies.Locate(Families(profile), profile.Model) is { } hit)
            {
                var model = ModelFamilies.Resolve(hit.Family, ModelSelection.EffortForPick(defaultEntry, level));
                if (model == profile.Model) return;
                if (settings.Update(_ => profile.Model = model) is { Count: > 0 } saved) throw new IOException(string.Join(" ", saved));
            }
            else
            {
                var effort = ModelSelection.EffortForPick(defaultEntry, level);
                if (effort == profile.Effort) return;
                if (settings.Update(_ => profile.Effort = effort) is { Count: > 0 } saved) throw new IOException(string.Join(" ", saved));
            }
            await invalidate(profile.Id);
        }
        catch (Exception ex)
        {
            log.Error($"changing the effort for {profile.Id} failed", ex);
            try { settings.Update(_ => { profile.Model = previousModel; profile.Effort = previousEffort; }); }
            catch (Exception undo) { log.Error("restoring the previous effort failed", undo); }
            notify(L.F(Strings.Bar_ModelNotSaved, ex.Message), InfoBarSeverity.Warning);
            popup.DispatcherQueue.TryEnqueue(Refresh);
        }
    }

    /// <summary>Fills the model list (cached per connection). Quiet = background preload: problems are only logged.</summary>
    private async Task LoadModelsAsync(bool quiet = false)
    {
        var profile = Current;
        if (profile is null) return;
        try
        {
            var list = await models.GetAsync(profile, refresh: false, CancellationToken.None);
            // Same list as shown already (the usual case when the dropdown opens): leave the open dropdown alone.
            if (_loaded.TryGetValue(profile.Id, out var shown) && shown.SequenceEqual(list)) return;
            _loaded[profile.Id] = list;
            if (Current != profile) return; // switched meanwhile
            _updating = true;
            FillModels(profile);
            FillEffort(profile);
            SetEnabled(_enabled); // levels just arrived: enable the effort picker
        }
        catch (ModelListException ex) { log.Info($"model list: {ex.Message}"); if (!quiet) notify(ex.Message, InfoBarSeverity.Warning); }
        catch (Exception ex) { log.Error("model list failed", ex); if (!quiet) notify(L.F(Strings.Bar_ModelListFailed, ex.Message), InfoBarSeverity.Warning); }
        finally { _updating = false; }
        QueueLayout();
    }

    private void BuildPromptMenu()
    {
        popup.PromptMenu.Items.Clear();
        var profile = Current;
        var active = profile?.Prompt ?? settings.Current.Chat.DefaultPrompt;
        foreach (var name in prompts.List())
        {
            var item = new ToggleMenuFlyoutItem { Text = name, IsChecked = name == active };
            item.Click += async (_, _) =>
            {
                if (profile is null) return;
                try
                {
                    if (settings.Update(_ => profile.Prompt = name == settings.Current.Chat.DefaultPrompt ? null : name) is { Count: > 0 } saved)
                        throw new IOException(string.Join(" ", saved));
                    await invalidate(profile.Id);
                    notify(L.F(Strings.Bar_PromptChosen, name), InfoBarSeverity.Informational);
                }
                catch (Exception ex) // an async void handler: nothing may escape
                {
                    log.Error("choosing the prompt failed", ex);
                    notify(L.F(Strings.Bar_PromptFailed, ex.Message), InfoBarSeverity.Warning);
                }
            };
            popup.PromptMenu.Items.Add(item);
        }
        popup.PromptMenu.Items.Add(new MenuFlyoutSeparator());
        var edit = new MenuFlyoutItem { Text = L.F(Strings.Bar_EditPrompt, active) };
        edit.Click += (_, _) => { popup.HidePopup(); CliRunner.OpenInEditor(prompts.PathFor(active)); };
        var create = new MenuFlyoutItem { Text = Strings.Bar_NewPrompt };
        create.Click += (_, _) => { popup.HidePopup(); CliRunner.OpenInEditor(prompts.PathFor(prompts.Create())); };
        var folder = new MenuFlyoutItem { Text = Strings.Prompts_OpenFolder };
        folder.Click += (_, _) => { popup.HidePopup(); CliRunner.OpenFolder(prompts.Directory); };
        popup.PromptMenu.Items.Add(edit);
        popup.PromptMenu.Items.Add(create);
        popup.PromptMenu.Items.Add(folder);
    }
}
