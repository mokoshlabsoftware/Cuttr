using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Cuttr.App;

public sealed class PromptCollectionsWindow : Window
{
    private readonly PromptCollectionStore store;
    private readonly List<PromptList> projectLists;
    private List<PromptCollection> collections = [];
    private readonly ListBox library = new() { DisplayMemberPath = "Name" };
    private readonly StackPanel listRows = new();
    private readonly TextBox search = L.With(new global::System.Windows.Controls.TextBox(){ Margin = new(0, 8, 0, 10)}, "ToolTip", L.Get("DxBaBU"));
    private readonly TextBox collectionName = new() { Margin = new(0, 6, 0, 12), MaxLength = 200 };
    private readonly TextBox preview = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock heading = new(), message = new(), selectionLabel = new();
    private readonly Button add, save, export;
    private readonly TabControl tabs = new() { BorderThickness = new(0), Background = Brushes.Transparent };
    private readonly Dictionary<CheckBox, PromptPreset> choices = [];
    private readonly string? selectedId;
    private readonly bool canInsert;
    private readonly bool loadIntoList;
    public event Action<IReadOnlyList<PromptPreset>>? Insert;
    internal IReadOnlyList<PromptPreset> Selection => choices.Where(pair => pair.Key.IsChecked == true).Select(pair => pair.Value).ToArray();

    private Brush B(string name) => (Brush)FindResource(name);
    private TextBlock Label(string text, int size = 13) => L.With(new global::System.Windows.Controls.TextBlock(){ FontSize = size,TextWrapping = TextWrapping.Wrap,Foreground = B("TextBrush") }, "Text", text);
    private Button ActionButton(string title, Action action)
    {
        var button = L.With(new Button { }, "Content", title);
        L.Set(button, "AutomationName", title);
        button.Click += (_, _) => Guard(action);
        return button;
    }

    public PromptCollectionsWindow(IEnumerable<PromptList> projectLists, PromptCollectionStore store, string? selectedId = null, bool canInsert = true, bool loadIntoList = false)
    {
        this.store = store; this.projectLists = projectLists.ToList(); this.selectedId = selectedId; this.canInsert = canInsert;
        this.loadIntoList = loadIntoList;
        L.Set(this, "Title", loadIntoList ? L.Get("CcqZiK") : L.Get("D5YYnx")); Width = 920; Height = 680; MinWidth = 740; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = B("WindowBrush"); Foreground = B("TextBrush"); SetResourceReference(FontFamilyProperty,SystemFonts.MessageFontFamilyKey); FontSize = 13;
        var root = new Grid { Margin = new(22) }; L.Set(this, "Content", root);
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) root.RowDefinitions.Add(new() { Height = height });
        root.Children.Add(Label(L.Get("D5YYnx"), 24));
        var intro = Label(loadIntoList ? L.Get("DOJt4k") : L.Get("DSBMhL"));
        intro.Foreground = B("MutedBrush"); intro.Margin = new(0, 8, 0, 18); Grid.SetRow(intro, 1); root.Children.Add(intro);
        var body = new Grid(); body.ColumnDefinitions.Add(new() { Width = new GridLength(270) }); body.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); Grid.SetRow(body, 2); root.Children.Add(body);
        var left = new DockPanel { Margin = new(0, 0, 18, 0) }; body.Children.Add(left);
        tabs.Items.Add(L.With(new TabItem { }, "Header", L.Get("EDEQrM")));
        if (!loadIntoList) tabs.Items.Add(L.With(new TabItem { }, "Header", L.Get("Ebi334")));
        tabs.SelectedIndex = 0;
        DockPanel.SetDock(tabs, Dock.Top); left.Children.Add(tabs);
        var searchArea = new StackPanel { Margin = new(0, 10, 0, 0) };
        searchArea.Children.Add(Label(L.Get("CCha3j"), 12)); searchArea.Children.Add(search);
        L.Set(search, "AutomationName", L.Get("CN0a7v")); DockPanel.SetDock(searchArea, Dock.Top); left.Children.Add(searchArea);
        var load = ActionButton(loadIntoList ? L.Get("EiurSi") : L.Get("AFEVuv"), LoadDialog); DockPanel.SetDock(load, Dock.Bottom); left.Children.Add(load);
        L.Set(library, "AutomationName", L.Get("EbHtun")); left.Children.Add(library);
        var right = new Grid(); Grid.SetColumn(right, 1); body.Children.Add(right);
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(1, GridUnitType.Star) }) right.RowDefinitions.Add(new() { Height = height });
        heading.FontSize = 18; heading.TextWrapping = TextWrapping.Wrap; right.Children.Add(heading);
        L.Set(collectionName, "AutomationName", L.Get("AdGIIP")); Grid.SetRow(collectionName, 1); right.Children.Add(collectionName);
        var selectTools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 6, 0, 6) };
        if (!loadIntoList)
        {
            selectTools.Children.Add(ActionButton(L.Get("AP0C9Z"), () => SetAll(true))); selectTools.Children.Add(ActionButton(L.Get("Cum0Hy"), () => SetAll(false)));
        }
        selectionLabel.VerticalAlignment = VerticalAlignment.Center; selectionLabel.Margin = new(8, 0, 0, 0); selectTools.Children.Add(selectionLabel); Grid.SetRow(selectTools, 2); right.Children.Add(selectTools);
        var scroll = L.With(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, "Content", listRows); Grid.SetRow(scroll, 3); right.Children.Add(scroll);
        var previewLabel = Label(L.Get("DdjbNg"), 12); previewLabel.Margin = new(0, 12, 0, 6); previewLabel.Foreground = B("MutedBrush"); Grid.SetRow(previewLabel, 4); right.Children.Add(previewLabel);
        L.Set(preview, "AutomationName", L.Get("AxT8jW")); Grid.SetRow(preview, 5); right.Children.Add(preview);
        message.TextWrapping = TextWrapping.Wrap; message.Foreground = B("MutedBrush"); message.Margin = new(0, 16, 0, 12); Grid.SetRow(message, 3); root.Children.Add(message);
        var actions = new DockPanel(); Grid.SetRow(actions, 4); root.Children.Add(actions);
        save = ActionButton(L.Get("AKgP5r"), SaveDialog); actions.Children.Add(save);
        export = ActionButton(L.Get("BHEVVn"), ExportDialog); actions.Children.Add(export);
        var close = ActionButton(L.Get("CErxrx"), Close); close.IsCancel = true; DockPanel.SetDock(close, Dock.Right); actions.Children.Add(close);
        add = ActionButton(loadIntoList ? L.Get("ERiVjT") : L.Get("BCmBUo"), InsertSelected); add.Background = B("AccentBrush"); add.Foreground = B("WindowBrush"); DockPanel.SetDock(add, Dock.Right); actions.Children.Add(add);
        library.SelectionChanged += (_, _) => { if (tabs.SelectedIndex == 0) ShowLibrarySelection(); };
        search.TextChanged += (_, _) => FilterLibrary();
        tabs.SelectionChanged += (_, e) => { if (!ReferenceEquals(e.Source, tabs)) return; ShowTab(); };
        collectionName.TextChanged += (_, _) => UpdateActions();
        Guard(() => ReloadLibrary());
        if (selectedId != null && !loadIntoList) tabs.SelectedIndex = 1;
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or NotSupportedException or ArgumentException)
        { message.Foreground = B("WarningBrush"); L.Set(message, "Text", error.Message); }
    }
    private void Notice(string text) { message.Foreground = B("MutedBrush"); L.Set(message, "Text", text); }
    internal void ReloadLibrary(PromptCollection? select = null)
    {
        collections = store.Load(out var skipped);
        var starter = PromptCollectionStore.Starter;
        if (!collections.Any(c => Json.Encode(c) == Json.Encode(starter))) collections.Insert(0, starter);
        FilterLibrary();
        if (select != null) library.SelectedItem = collections.FirstOrDefault(c => Json.Encode(c) == Json.Encode(select));
        Notice(skipped > 0 ? L.Format("CGNE2y", skipped) : L.Get("CwnIYz"));
    }
    private void FilterLibrary()
    {
        var selected = library.SelectedItem;
        var query = search.Text.Trim();
        library.ItemsSource = collections.Where(c => (c.Name + "\n" + string.Join('\n', c.Lists.Select(p => p.Name + "\n" + p.Text))).Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        library.SelectedItem = selected;
        if (library.SelectedIndex < 0 && library.Items.Count > 0) library.SelectedIndex = 0;
        if (tabs.SelectedIndex == 0) ShowLibrarySelection();
    }
    private void ShowTab()
    {
        var project = tabs.SelectedIndex == 1;
        search.IsEnabled = library.IsEnabled = !project;
        collectionName.Visibility = project ? Visibility.Visible : Visibility.Collapsed;
        save.Visibility = project ? Visibility.Visible : Visibility.Collapsed;
        export.Visibility = project ? Visibility.Collapsed : Visibility.Visible;
        if (project)
        {
            L.Set(heading, "Text", L.Get("Eb4TME"));
            if (string.IsNullOrWhiteSpace(collectionName.Text)) L.Set(collectionName, "Text", L.Get("Cos2Ei"));
            ShowLists(projectLists.Select(p => new PromptPreset { Name = p.Name, Text = p.Text }).ToList(), selectedId == null ? null : projectLists.FindIndex(p => p.Id == selectedId));
            Notice(projectLists.Count == 0 ? L.Get("AX6VhV") : L.Get("EWm0JD"));
        }
        else ShowLibrarySelection();
    }
    private void ShowLibrarySelection()
    {
        collectionName.Visibility = save.Visibility = Visibility.Collapsed; export.Visibility = Visibility.Visible;
        var selected = library.SelectedItem as PromptCollection;
        L.Set(heading, "Text", selected?.Name ?? L.Get("CQJFWH"));
        ShowLists(selected?.Lists ?? []);
    }
    private void ShowLists(IReadOnlyList<PromptPreset> lists, int? selectedIndex = null)
    {
        choices.Clear(); listRows.Children.Clear(); preview.Clear();
        if (loadIntoList) selectedIndex = lists.ToList().FindIndex(p => p.Count > 0);
        for (int i = 0; i < lists.Count; i++)
        {
            var preset = lists[i];
            var row = new DockPanel { Margin = new(0, 0, 0, 4) };
            var view = ActionButton(L.Get("Cqhh9p"), () => { L.Set(preview, "Text", preset.Text); }); view.Padding = new(8, 3, 8, 3); DockPanel.SetDock(view, Dock.Right); row.Children.Add(view);
            var check = L.With(new CheckBox { IsEnabled = preset.Count > 0,IsChecked = preset.Count > 0 && (selectedIndex == null || i == selectedIndex),VerticalAlignment = VerticalAlignment.Center,Foreground = B("TextBrush") }, "Content", L.Format("D4tKY7", preset.Name, preset.Count));
            // Long list names must not push the action out of view.
            L.Set(check, "Content", L.With(L.With(new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis}, "Text", L.Format("D4tKY7", preset.Name, preset.Count)), "ToolTip", preset.Name));
            L.Set(check, "AutomationName", L.Concat(L.Get("Cvq1xf"),preset.Name));
            check.Checked += (_, _) =>
            {
                if (loadIntoList)
                    foreach (var other in choices.Keys.Where(other => other != check)) other.IsChecked = false;
                L.Set(preview, "Text", preset.Text); UpdateActions();
            };
            check.Unchecked += (_, _) => UpdateActions();
            choices[check] = preset; row.Children.Add(check); listRows.Children.Add(row);
        }
        L.Set(preview, "Text", Selection.FirstOrDefault()?.Text ?? ""); UpdateActions();
    }
    private void SetAll(bool value) { foreach (var check in choices.Keys) check.IsChecked = check.IsEnabled && value; }
    private void UpdateActions()
    {
        var count = Selection.Count; L.Set(selectionLabel, "Text", L.Format("DT6Nj6", count));
        add.IsEnabled = count > 0 && canInsert && (!loadIntoList || count == 1);
        L.Set(add, "ToolTip", !canInsert ? L.Get("ECC2OV") : loadIntoList ? L.Get("DOvFJu") : L.Get("EjWt9m"));
        save.IsEnabled = count > 0 && !string.IsNullOrWhiteSpace(collectionName.Text);
        export.IsEnabled = library.SelectedItem is PromptCollection;
    }
    internal void InsertSelected()
    {
        if (!canInsert || Selection.Count == 0 || (loadIntoList && Selection.Count != 1)) return;
        Insert?.Invoke(Selection.Select(p => new PromptPreset { Name = p.Name, Text = p.Text }).ToArray());
        Close();
    }
    internal PromptCollection SaveSelection(string path, string name)
    {
        var collection = new PromptCollection { Name = name.Trim(), Lists = Selection.Select(p => new PromptPreset { Name = p.Name, Text = p.Text }).ToList() };
        PromptCollectionStore.Write(path, collection);
        try { store.Remember(collection); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new IOException(L.Format("Bp1CUx", path, error.Message), error); }
        tabs.SelectedIndex = 0; search.Clear(); ReloadLibrary(collection);
        Notice(L.Format("Au7JEO", collection.Lists.Count, path));
        return collection;
    }
    internal void ImportPath(string path)
    {
        var collection = loadIntoList && Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase)
            ? new PromptCollection { Name = Path.GetFileNameWithoutExtension(path), Lists = [PromptListFiles.Read(path)] }
            : PromptCollectionStore.Read(path);
        store.Remember(collection);
        tabs.SelectedIndex = 0; search.Clear(); ReloadLibrary(collection);
        Notice(loadIntoList ? L.Format("DMETbI", collection.Name) : L.Format("AkRwPa", collection.Name));
    }
    private void LoadDialog()
    {
        var dialog = new OpenFileDialog { Title = loadIntoList ? L.Get("BrLmao") : L.Get("CdqSIR"), Filter = loadIntoList ? PromptListFiles.Filter : L.Get("AIc8nE") };
        if (dialog.ShowDialog(this) == true) ImportPath(dialog.FileName);
    }
    private static SaveFileDialog SavePicker(string name) => new()
    {
        Title = L.Get("BlHXI7"), Filter = L.Get("AIc8nE"), DefaultExt = ".cuttr-prompts", AddExtension = true,
        FileName = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c))
    };
    private void SaveDialog()
    {
        var dialog = SavePicker(collectionName.Text.Trim());
        if (dialog.ShowDialog(this) == true) SaveSelection(dialog.FileName, collectionName.Text);
    }
    private void ExportDialog()
    {
        if (library.SelectedItem is not PromptCollection collection) return;
        var dialog = SavePicker(collection.Name);
        if (dialog.ShowDialog(this) == true) { PromptCollectionStore.Write(dialog.FileName, collection); Notice(L.Format("DnZDv4", dialog.FileName)); }
    }
    internal void ShowProjectLists() => tabs.SelectedIndex = 1;
}
