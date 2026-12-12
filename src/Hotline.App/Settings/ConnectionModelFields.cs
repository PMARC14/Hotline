using Hotline.Core.Backends;
using Hotline.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hotline.App.Settings;

internal sealed class ConnectionModelFields(SettingsPageContext context, ModelCatalog models)
{
    internal void AddTo(StackPanel host, ConnectionProfile p, ConnectionTypeInfo info, Func<Action<ConnectionProfile>, Task> save)
    {
        // The first entry is "no override", known by its place (see ModelSelection); only typed text can say it in words.
        var def = Strings.Common_Default;
        var model = new ComboBox { IsEditable = true, MinWidth = 260 };
        // Selects the model (an entry after the default one, added when missing), or the default entry for null.
        void Show(string? id)
        {
            if (id is null) { model.SelectedIndex = 0; return; }
            var index = model.Items.Skip(1).Cast<object>().ToList().FindIndex(i => i as string == id);
            if (index < 0) { model.Items.Add(id); index = model.Items.Count - 2; }
            model.SelectedIndex = index + 1;
        }
        model.Items.Add(def);
        Show(string.IsNullOrWhiteSpace(p.Model) ? null : p.Model);
        var status = new InfoBar { IsClosable = true };
        var filling = false;
        async Task LoadModels(bool refresh)
        {
            try
            {
                var list = await models.GetAsync(p, refresh, CancellationToken.None);
                // Only while refilling: a pick made during the (slow) load must still save. A typed model isn't an item,
                // so its text is the current choice.
                filling = true;
                var current = model.SelectedItem is string picked
                    ? (model.SelectedIndex == 0 ? null : picked)
                    : ModelSelection.IsDefaultText(model.Text, def) ? null : model.Text.Trim();
                model.Items.Clear();
                model.Items.Add(def);
                foreach (var m in list) model.Items.Add(m.Id);
                Show(current);
                filling = false;
                status.Severity = InfoBarSeverity.Success;
                status.Message = ModelCatalog.Describe(list, p.Model);
            }
            catch (ModelListException ex) { status.Severity = InfoBarSeverity.Error; status.Message = ex.Message; }
            catch (Exception ex) { context.Log.Error("model list failed", ex); status.Severity = InfoBarSeverity.Error; status.Message = ex.Message; }
            finally { filling = false; }
            status.IsOpen = true;
        }
        model.DropDownOpened += async (_, _) => await LoadModels(false);
        model.SelectionChanged += async (_, _) =>
        {
            if (filling || model.SelectedItem is not string m) return;
            var value = model.SelectedIndex == 0 ? null : m;
            if (value != p.Model) await save(x => x.Model = value);
        };
        model.TextSubmitted += async (_, e) =>
        {
            // Handled before the first await: otherwise the ComboBox also selects the typed text, SelectionChanged saves
            // it a second time (a second backup set) and a slow first save can land after it.
            e.Handled = true;
            var value = ModelSelection.IsDefaultText(e.Text, def) ? null : e.Text.Trim();
            // The box shows what was saved: the typed model becomes an item and the selection (LoadModels keeps the
            // selected item over the text, so a stale selection would put the old model back on the next refill).
            filling = true;
            Show(value);
            filling = false;
            if (value != p.Model) await save(x => x.Model = value);
        };
        host.Children.Add(context.Card(Strings.Conn_DefaultModel, null, model));

        if (info.EffortLevels.Count > 0)
        {
            var effort = new ComboBox { MinWidth = 160 };
            effort.Items.Add(new ComboBoxItem { Content = def, Tag = "" });
            foreach (var l in info.EffortLevels) effort.Items.Add(new ComboBoxItem { Content = L.Effort(l), Tag = l });
            var chosen = p.Effort is { } e && info.EffortLevels.Contains(e) ? e : "";
            effort.SelectedItem = effort.Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == chosen);
            effort.SelectionChanged += async (_, _) =>
            {
                if (effort.SelectedItem is ComboBoxItem { Tag: string v }) await save(x => x.Effort = v.Length == 0 ? null : v);
            };
            host.Children.Add(context.Card(Strings.Conn_DefaultEffort, null, effort));
        }

        var test = new Button { Content = Strings.Conn_Test };
        test.Click += async (_, _) => await LoadModels(true);
        host.Children.Add(test);
        host.Children.Add(status);
    }
}
