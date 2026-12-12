namespace Hotline.Core.Chat;

public static class HistorySelection
{
    /// <summary>Keep the selected chat as results arrive, falling back to the list's default.</summary>
    public static int AfterRefill(HistoryList.View view, string? selectedId)
    {
        for (var i = 0; i < view.Items.Count; i++)
            if (view.Items[i].Id == selectedId) return i;
        return view.Selected;
    }
}
