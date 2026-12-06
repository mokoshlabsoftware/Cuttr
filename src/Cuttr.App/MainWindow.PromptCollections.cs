namespace Cuttr.App;

public partial class MainWindow
{
    private void OpenPromptCollections(string? selectedId = null)
    {
        if (busy) return;
        var dialog = new PromptCollectionsWindow(document?.PromptLists ?? [], new PromptCollectionStore(PromptCollectionStore.DefaultDirectory), selectedId, document != null) { Owner = Shell };
        dialog.Insert += presets =>
        {
            if (document == null || busy) return;
            SetMode("Nodes");
            graph.AddPresets(presets);
            L.Set(status, "Text", L.Format("Ed9qbJ", presets.Count));
        };
        dialog.ShowDialog();
    }
}
