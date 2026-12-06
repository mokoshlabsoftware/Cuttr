using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunCollectionsTest()
    {
        var directory = Path.Combine(App.Artifacts, "collections-test"); Directory.CreateDirectory(directory);
        var checks = new List<string>();
        File.Delete(Path.Combine(directory, "report.json"));
        void Check(bool condition, string label)
        { if (!condition) throw new InvalidOperationException(label); checks.Add(label); File.WriteAllLines(Path.Combine(directory, "steps.log"), checks); }
        bool Reject(Action action)
        { try { action(); return false; } catch (Exception e) when (e is IOException or InvalidDataException or JsonException) { return true; } }
        PromptCollectionsWindow? dialog = null;
        IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i); yield return child;
                foreach (var nested in Descendants(child)) yield return nested;
            }
        }
        try
        {
            var libraryDirectory = Path.Combine(directory, "library-" + Guid.NewGuid().ToString("N"));
            var store = new PromptCollectionStore(libraryDirectory);
            var path = Path.Combine(directory, "character.cuttr-prompts");
            var starter = PromptCollectionStore.Starter;
            starter.Lists[0].Name = "Body parts 日本語";
            PromptCollectionStore.Write(path, starter);
            var restored = PromptCollectionStore.Read(path);
            Check(restored.Lists[0].Name == starter.Lists[0].Name && restored.Lists[0].Text == starter.Lists[0].Text && restored.Lists[1].Count == 5, "Portable collection retains Unicode names and exact prompt text");
            Check(!File.ReadAllText(path).Contains("\"id\"") && !File.ReadAllText(path).Contains("\"count\""), "Collection contains only versioned preset data, without node identity or computed values");
            store.Remember(restored); store.Remember(restored);
            Check(new PromptCollectionStore(libraryDirectory).Load(out _).Count == 1, "Library survives a fresh store instance and repeated import does not duplicate it");
            var before = File.ReadAllText(path);
            Check(Reject(() => PromptCollectionStore.Write(path, new() { Name = "Invalid", Lists = [] })) && File.ReadAllText(path) == before, "Invalid save preserves the existing collection");
            var invalid = Path.Combine(libraryDirectory, "invalid.cuttr-prompts");
            File.WriteAllText(invalid, "{broken");
            Check(store.Load(out var skipped).Count == 1 && skipped == 1, "Corrupt library entry does not hide valid collections");
            foreach (var content in new[] { "{}", "null", "{\"format\":\"cuttr-prompt-collection\",\"version\":2,\"name\":\"Future\",\"lists\":[]}", "{\"format\":\"cuttr-prompt-collection\",\"version\":1,\"name\":\"Nulls\",\"lists\":[null]}" })
            { File.WriteAllText(invalid, content); Check(Reject(() => PromptCollectionStore.Read(invalid)), "Reject malformed collection: " + content); }
            File.WriteAllText(invalid, new string(' ', 4 * 1024 * 1024 + 1));
            Check(Reject(() => PromptCollectionStore.Read(invalid)), "Oversized import is rejected before parsing");
            await OpenPath(Path.Combine(App.Root, "tests", "fixtures", "grouped.psd"));
            SetMode("Nodes");
            var sourceCount = document!.Layers.Count;
            var undoBefore = undo.Count;
            var added = graph.AddPresets(restored.Lists);
            Check(document.PromptLists.Count == 2 && document.Connections.Count == 0 && graph.SourceNodeCount == sourceCount, "Inserting collection appends independent unattached nodes and preserves source nodes");
            Check(undo.Count == undoBefore + 1, "Multiple inserted lists form one undo action");
            Undo(); Check(document!.PromptLists.Count == 0, "Undo removes the entire inserted collection");
            Redo(); Check(document!.PromptLists.Count == 2, "Redo restores the entire collection");
            var again = graph.AddPresets(restored.Lists);
            Check(document.PromptLists.Select(p => p.Id).Distinct().Count() == 4, "Repeated insertion always creates fresh node IDs");
            again[0].Text = "changed local copy";
            Check(restored.Lists[0].Text == starter.Lists[0].Text && document.PromptLists[0].Text == starter.Lists[0].Text, "Editing an inserted copy leaves library and earlier nodes intact");
            graph.Connect(document.PromptLists[0].Id, document.Layers.First(l => l.HasPixels).Id);
            Check(document.Connections.Count == 1, "Imported lists connect through the existing graph operation");
            var listFile = Path.Combine(directory, "single.cuttr-prompts");
            var textFile = Path.Combine(directory, "日本語.txt");
            var single = new PromptPreset { Name = "Saved 日本語", Text = "face\r\n\r\nhair\nface\n日本語" };
            PromptListFiles.Write(listFile, single); PromptListFiles.Write(textFile, single);
            var singleRestored = PromptListFiles.Read(listFile);
            Check(singleRestored.Name == single.Name && singleRestored.Text == single.Text, "Single-list file preserves name, Unicode, and exact line endings");
            var textRestored = PromptListFiles.Read(textFile);
            Check(textRestored.Name == "日本語" && textRestored.Text == single.Text, "Plain-text import uses filename and preserves Unicode and exact prompt text");
            Check(Reject(() => PromptListFiles.Read(path)), "Node import rejects multiple lists without silently dropping any");
            var savedText = File.ReadAllText(textFile);
            Check(Reject(() => PromptListFiles.Write(textFile, new() { Name = "Empty", Text = "" })) && File.ReadAllText(textFile) == savedText, "Failed single-list save preserves the existing file");
            var target = document.PromptLists[0];
            var targetId = target.Id; var targetX = target.X; var targetY = target.Y;
            var oldName = target.Name; var oldText = target.Text;
            var connectionsBefore = Json.Encode(document.Connections);
            var loadUndoBefore = undo.Count;
            graph.ReplacePrompt(targetId, singleRestored);
            Check(target.Name == single.Name && target.Text == single.Text && target.X == targetX && target.Y == targetY && Json.Encode(document.Connections) == connectionsBefore, "Loading replaces only node contents and keeps its identity, position, and connections");
            Check(undo.Count == loadUndoBefore + 1 && dirty && document.OutputStale && graph.PreviewPrompt == "face", "Loading is one undo step, marks output stale, and resets the prompt preview");
            Undo();
            Check(document!.PromptLists[0].Name == oldName && document.PromptLists[0].Text == oldText && Json.Encode(document.Connections) == connectionsBefore, "Undo restores the old list without losing connections");
            Redo(); Check(document!.PromptLists[0].Text == single.Text, "Redo restores the loaded list");
            Undo();
            graph.UpdateLayout();
            var fileButtons = Descendants(graph).OfType<Button>().Where(b => AutomationProperties.GetName(b).StartsWith("Load prompt list: ") || AutomationProperties.GetName(b).StartsWith("Save prompt list: ")).ToArray();
            Check(fileButtons.Length == document!.PromptLists.Count * 2 && fileButtons.All(b => b.ActualWidth > 0 && b.TranslatePoint(new Point(), (UIElement)b.Parent).X + b.ActualWidth <= ((FrameworkElement)b.Parent).ActualWidth + 1), "Each prompt node exposes Load and Save buttons within its action row");
            var nodeCanvas = new Controls.NodeCanvas();
            var emptyNode = new PromptList(); nodeCanvas.Bind(new Document { PromptLists = [emptyNode] });
            string? requestedLoad = null, requestedSave = null;
            nodeCanvas.LoadPromptRequested += id => requestedLoad = id; nodeCanvas.SavePromptRequested += id => requestedSave = id;
            var emptySave = Descendants(nodeCanvas).OfType<Button>().Single(b => AutomationProperties.GetName(b).StartsWith("Save prompt list: "));
            Check(!emptySave.IsEnabled, "Empty node disables Save");
            Descendants(nodeCanvas).OfType<TextBox>().Single(b => AutomationProperties.GetName(b).StartsWith("Prompts: ")).Text = "hair";
            var emptyLoad = Descendants(nodeCanvas).OfType<Button>().Single(b => AutomationProperties.GetName(b).StartsWith("Load prompt list: "));
            emptyLoad.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); emptySave.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(emptySave.IsEnabled && requestedLoad == emptyNode.Id && requestedSave == emptyNode.Id, "Editing enables Save and both node actions request the correct list");
            var nodeBitmap = new RenderTargetBitmap((int)graph.ActualWidth, (int)graph.ActualHeight, 96, 96, PixelFormats.Pbgra32); nodeBitmap.Render(graph);
            var nodeEncoder = new PngBitmapEncoder(); nodeEncoder.Frames.Add(BitmapFrame.Create(nodeBitmap));
            using (var stream = File.Create(Path.Combine(directory, "prompt-list.png"))) nodeEncoder.Save(stream);
            dialog = new PromptCollectionsWindow(document.PromptLists, store, document.PromptLists[0].Id) { Owner = Shell };
            dialog.Show(); await Dispatcher.Yield(DispatcherPriority.Render);
            Check(dialog.Selection.Count == 1 && dialog.Selection[0].Name == starter.Lists[0].Name, "Save-to-collection opens project lists with only the selected node checked");
            var saved = dialog.SaveSelection(Path.Combine(directory, "selection.cuttr-prompts"), "My body prompts");
            Check(saved.Lists.Count == 1 && store.Load(out _).Count == 2, "Saving selected project lists writes a portable file and persists in the library");
            dialog.ImportPath(path);
            Check(dialog.Selection.Count == 2, "Loading a collection selects its lists for insertion");
            var searchBox = Descendants(dialog).OfType<TextBox>().Single(c => AutomationProperties.GetName(c) == "Search prompt collections");
            searchBox.Text = "no-such-collection-12345";
            var addButton = Descendants(dialog).OfType<Button>().Single(c => AutomationProperties.GetName(c) == "Add to canvas");
            Check(dialog.Selection.Count == 0 && !addButton.IsEnabled, "Empty search clears selection and disables insertion");
            searchBox.Text = "cat ears";
            Check(dialog.Selection.Count == 2, "Search finds collections by prompt text");
            searchBox.Clear(); dialog.ImportPath(path);
            var invalidSelection = dialog.Selection.Select(p => p.Text).ToArray();
            Check(Reject(() => dialog.ImportPath(invalid)) && dialog.Selection.Select(p => p.Text).SequenceEqual(invalidSelection), "Failed import leaves the current library selection intact");
            dialog.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)dialog.ActualWidth, (int)dialog.ActualHeight, 96, 96, PixelFormats.Pbgra32); bitmap.Render(dialog);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(Path.Combine(directory, "library.png"))) encoder.Save(stream);
            dialog.Width = dialog.MinWidth; dialog.Height = dialog.MinHeight; dialog.UpdateLayout();
            Check(Descendants(dialog).OfType<Button>().Where(b => b.IsVisible).All(b =>
            {
                var point = b.TranslatePoint(new Point(), (UIElement)dialog.Content);
                return point.X >= 0 && point.Y >= 0 && point.X + b.ActualWidth <= ((FrameworkElement)dialog.Content).ActualWidth + 1 && point.Y + b.ActualHeight <= ((FrameworkElement)dialog.Content).ActualHeight + 1;
            }), "Library buttons remain within the layout at minimum window size");
            var priorCount = document.PromptLists.Count;
            dialog.Insert += presets => graph.AddPresets(presets); addButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); dialog = null;
            Check(document.PromptLists.Count == priorCount + 2, "Library Add to canvas action inserts the selected lists");
            Check(!nodeActions.Children.OfType<Button>().Any(b => b.Content is "Body preset" or "Head preset"), "Body and Head presets are absent from the upper toolbar");
            dialog = new PromptCollectionsWindow([], store, loadIntoList: true) { Owner = Shell };
            dialog.Show(); await Dispatcher.Yield(DispatcherPriority.Render);
            Check(dialog.Selection.Count == 1 && dialog.Selection[0].Text == string.Join('\n', Presets.Body), "Node Load offers the built-in Body parts list from Character parts");
            var headChoice = Descendants(dialog).OfType<CheckBox>().Single(b => AutomationProperties.GetName(b) == "Include Head details");
            headChoice.IsChecked = true;
            Check(dialog.Selection.Count == 1 && dialog.Selection[0].Text == string.Join('\n', Presets.Head), "Selecting Head details switches the node loader to that one list");
            dialog.ImportPath(textFile);
            Check(dialog.Selection.Count == 1 && dialog.Selection[0].Text == single.Text, "Node loader still supports plain-text files");
            dialog.ImportPath(path);
            Check(dialog.Selection.Count == 1, "Node loader selects only one list from a multi-list file");
            headChoice = Descendants(dialog).OfType<CheckBox>().Single(b => AutomationProperties.GetName(b) == "Include Head details");
            headChoice.IsChecked = true;
            var loadButton = Descendants(dialog).OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Load into list");
            var listCountBefore = document.PromptLists.Count;
            var listBeforeLoad = document.PromptLists[0].Text;
            var linksBeforeLoad = Json.Encode(document.Connections);
            dialog.Insert += presets => graph.ReplacePrompt(document.PromptLists[0].Id, presets.Single());
            loadButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); dialog = null;
            Check(document.PromptLists.Count == listCountBefore && document.PromptLists[0].Text == string.Join('\n', Presets.Head) && Json.Encode(document.Connections) == linksBeforeLoad, "Load into list replaces the current node with Head details and preserves its connections");
            Undo(); Check(document!.PromptLists[0].Text == listBeforeLoad, "Undo restores the node after loading a collection preset");
            await SaveTo(Path.Combine(directory, "collections.cuttr"));
            var expected = document.PromptLists.Select(p => (p.Id, p.Name, p.Text)).ToArray();
            await OpenPath(Path.Combine(directory, "collections.cuttr"));
            Check(document!.PromptLists.Select(p => (p.Id, p.Name, p.Text)).SequenceEqual(expected) && document.Connections.Count == 1, "Project save and reload preserve inserted lists, edits, and connections");
            File.WriteAllText(Path.Combine(directory, "report.json"), Json.Encode(new { status = "passed", checks }));
        }
        catch (Exception error) { File.WriteAllText(Path.Combine(directory, "report.json"), Json.Encode(new { status = "failed", checks, error = error.ToString() })); }
        finally { dialog?.Close(); dirty = false; closingApproved = true; Close(); }
    }
}
