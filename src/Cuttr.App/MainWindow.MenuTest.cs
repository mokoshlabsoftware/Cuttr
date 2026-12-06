using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunFileMenuTest()
    {
        var directory = Path.Combine(App.Artifacts, "file-menu");
        Directory.CreateDirectory(directory);
        var checks = new List<string>();
        void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException(label);
            checks.Add(label);
        }
        void Capture(FrameworkElement surface, string name)
        {
            surface.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth), (int)Math.Ceiling(surface.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(directory, name + ".png")); encoder.Save(stream);
        }
        async Task DropPng(string path)
        {
            var data = new DataObject(DataFormats.FileDrop, new[] { path });
            var drop = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null,
                [data, DragDropKeyStates.None, DragDropEffects.Copy, imageCanvas, new Point(20, 20)], null)!;
            drop.RoutedEvent = DragDrop.DropEvent;
            imageCanvas.RaiseEvent(drop);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (busy && DateTime.UtcNow < deadline) await Task.Delay(20);
            Check(drop.Handled && !busy, "PNG file drop completes through the window handler");
        }
        MainWindow? reopened = null;
        try
        {
            L.ChangeLanguage("en");
            var historyPath = Path.Combine(directory, "recent-files.json");
            recentFiles = new RecentFiles(historyPath);
            recentFiles.Clear();
            RefreshRecentFilesMenu();
            Check(recentFilesMenu.Items.Count == 1 && !((MenuItem)recentFilesMenu.Items[0]).IsEnabled, "Empty recent history shows a disabled placeholder");
            for (var i = 0; i < 12; i++) recentFiles.Remember(Path.Combine(directory, $"recent_{i}.psb"));
            var repeated = Path.Combine(directory, "recent_5.psb");
            recentFiles.Remember(repeated.ToUpperInvariant());
            recentFiles = new RecentFiles(historyPath);
            Check(recentFiles.Paths.Count == 10 && recentFiles.Paths[0] == repeated.ToUpperInvariant() && recentFiles.Paths.Count(p => p.Equals(repeated, StringComparison.OrdinalIgnoreCase)) == 1,
                "Recent history persists newest-first, caps at ten and deduplicates Windows paths without case sensitivity");
            recentFiles.Clear();
            Check(new RecentFiles(historyPath).Paths.Count == 0, "Clearing history persists across restarts");
            var brokenHistory = Path.Combine(directory, "invalid-recent-files.json");
            File.WriteAllText(brokenHistory, "not json");
            Check(new RecentFiles(brokenHistory).Paths.Count == 0, "Malformed history does not prevent startup");
            File.WriteAllText(brokenHistory, "[null,\"\",\"unsupported.txt\"]");
            Check(new RecentFiles(brokenHistory).Paths.Count == 0, "Invalid and unsupported history entries are ignored");
            RefreshRecentFilesMenu();
            liveNodePreview.IsChecked = false;
            await Dispatcher.Yield(DispatcherPriority.Render); UpdateLayout();
            var file = (MenuItem)mainMenu.Items[0];
            MenuItem Command(string id) => file.Items.OfType<MenuItem>().Single(item => L.InvariantText((string)item.Header) == L.InvariantText(L.Get(id)));
            var tools = (MenuItem)mainMenu.Items[3];
            MenuItem ToolCommand(string id) => tools.Items.OfType<MenuItem>().Single(item => L.InvariantText((string)item.Header) == L.InvariantText(L.Get(id)));
            Check(mainMenu.Items.Count == 5 && Shell.WindowStyle == WindowStyle.None, "Compact File, View, Layer, Tools and Help header replaces the native title row");
            Check(tools.Items[tools.Items.Count - 2] is Separator && ReferenceEquals(tools.Items[tools.Items.Count - 1], ToolCommand("AAALg1")), "Tools menu keeps Terminal last behind a separator");
            var layer = (MenuItem)mainMenu.Items[2];
            var mergeDown = layer.Items.OfType<MenuItem>().Single(item => item.InputGestureText == "Ctrl+E");
            var paste = layer.Items.OfType<MenuItem>().Single(item => item.InputGestureText == "Ctrl+V");
            Check(mergeDown.InputGestureText == "Ctrl+E" && !mergeDown.IsEnabled, "Layer menu advertises Merge down and disables it without an eligible Output selection");
            Check(paste.IsEnabled && (string)paste.Header == "Paste image as layer", "Layer menu offers image paste before a project is open");
            Check(!ToolCommand("COut01").IsEnabled && L.InvariantText((string)ToolCommand("COut01").ToolTip) == L.InvariantText(L.Get("COut02")), "Tools menu exposes the guarded output recalculation failsafe");
            tools.IsSubmenuOpen = true; await Dispatcher.Yield(DispatcherPriority.Render); UpdateLayout();
            var toolsPopup = (Popup)tools.Template.FindName("PART_Popup", tools);
            Capture((FrameworkElement)toolsPopup.Child, "tools-dropdown");
            tools.IsSubmenuOpen = false;
            Check(Command("C14hRY").IsEnabled && !Command("DxuDEA").IsEnabled && !Command("CvDfPd").IsEnabled, "Open is available before a document; Save and Save As are disabled");
            Check(Command("C14hRY").InputGestureText == "Ctrl+Alt+O" && Command("CvDfPd").InputGestureText == "Ctrl+Alt+S", "Project commands display TracerLab shortcuts");
            busy = true; UpdateControls();
            Check(!Command("C14hRY").IsEnabled && HandleProjectShortcut(Key.O, ModifierKeys.Control | ModifierKeys.Alt), "Busy operations block project loading from the menu and shortcut");
            Check(!recentFilesMenu.IsEnabled, "Open Recent is disabled during a busy operation");
            busy = false; UpdateControls();

            var pixels = new byte[] { 70, 50, 20, 128, 40, 30, 20, 255 };
            var bitmap = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 8);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var png = new MemoryStream();
            encoder.Save(png);
            var imagePath = Path.Combine(directory, "dropped.PNG");
            File.WriteAllBytes(imagePath, png.ToArray());
            await DropPng(imagePath);
            Check(document is { Width: 2, Height: 1, Layers: [{ Name: "dropped", HasPixels: true }] } && dirty,
                "Dropping a PNG before opening a project creates an unsaved project sized to that image");
            await PasteImage(new DataObject(DataFormats.Bitmap, bitmap));
            Check(document!.Layers.Count == 2 && document.Layers[^1].IsImportedImage && document.Layers[^1].Id == selectedLayerId,
                "Pasting a bitmap appends and selects a source layer");
            Undo();
            Check(document!.Layers.Count == 1, "Undo removes the pasted layer");
            Redo();
            Check(document!.Layers.Count == 2 && File.Exists(worker.Asset(document.Layers[^1].Image)), "Redo restores the pasted layer and its pixels");
            await PasteImage(new DataObject(DataFormats.UnicodeText, "plain text"));
            Check(document.Layers.Count == 2 && Equals(status.Text, L.Get("PstNoI")), "A text-only clipboard leaves the project intact and reports the missing image");
            dirty = false;

            await OpenPath(Path.Combine(App.Root, "tests", "fixtures", "grouped.psd"));
            Check(document != null && document.Layers.Count > 0, "Import a real layered PSD through the application");
            Check(ToolCommand("COut01").IsEnabled, "Output recalculation becomes available after opening a valid document");
            Check(recentFiles.Paths.Single() == Path.Combine(App.Root, "tests", "fixtures", "grouped.psd"), "Successful PSD import enters recent history");
            var node = graph.AddPrompt("Project round trip", "hand\nhair")!;
            var source = document!.Layers.First(layer => layer.HasPixels);
            graph.Connect(node.Id, source.Id);
            source.Cut = true; MarkEdited(true);
            var dimensions = (document.Width, document.Height);
            int originalLayers = document.Layers.Count;
            await DropPng(imagePath);
            File.Delete(imagePath);
            var clipboard = new DataObject();
            clipboard.SetData("PNG", new MemoryStream(png.ToArray()));
            clipboard.SetData(DataFormats.Bitmap, BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr32, null, new byte[4], 4));
            await PasteImage(clipboard);
            var imported = document.Layers[^1];
            Check((document.Width, document.Height) == dimensions && document.Layers.Count == originalLayers + 2 &&
                  document.Connections.Any(c => c.PromptListId == node.Id && c.LayerId == source.Id),
                "PNG drop and clipboard paste append layers to the edited PSD project and retain its canvas and connections");
            var importedBitmap = new FormatConvertedBitmap(BitmapFrame.Create(new Uri(worker.Asset(imported.Image))), PixelFormats.Bgra32, null, 0);
            var importedPixels = new byte[pixels.Length];
            importedBitmap.CopyPixels(importedPixels, 8, 0);
            Check(imported.Width == 2 && imported.Height == 1 && importedPixels.SequenceEqual(pixels),
                "Clipboard PNG takes precedence over the bitmap fallback and preserves alpha");
            Check(document.SourcePreview != null && imageCanvas.DisplayedItems.Count == 3 && imageCanvas.DisplayedItems[^1].Path == worker.Asset(imported.Image),
                "Both imported layers appear above the original PSD composite");
            await SetSourceVisibility(imported, false);
            await SetSourceVisibility(source, !source.Visible);
            Check(imageCanvas.DisplayedItems.Count == 2 && !imported.Visible,
                "Toggling imported and original layer visibility updates the composite independently");
            SetMode("Nodes");
            var path = Path.Combine(directory, "round-trip.cuttr");
            await SaveTo(path);
            Check(File.Exists(path) && !dirty && Command("DxuDEA").IsEnabled && Command("CvDfPd").IsEnabled, "Save creates a portable project and enables both project save commands");
            Check(recentFiles.Paths[0] == path && recentFiles.Paths.Count == 2, "Saving a project places it ahead of its source PSD in recent history");
            node.Text = "hand\nhair\nface"; graph.Rebuild(); MarkEdited(true); RefreshInspector();
            Check(Title.Contains("round-trip.cuttr") && Title.EndsWith(" *"), "Title shows the saved filename and unsaved changes");
            Command("DxuDEA").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (busy && DateTime.UtcNow < deadline) await Task.Delay(50);
            Check(!busy && !dirty, "File > Save Project invokes the real save operation and clears unsaved state");
            var tabSource=Path.Combine(App.Root,"tests","fixtures","grouped.psd");
            var originalDocument=document;
            MarkEdited(false);
            int undoCount=undo.Count;
            await Shell.OpenFiles([tabSource]);
            var secondTab=Shell.Active!;
            Check(secondTab!=this && secondTab.document!=null && secondTab.worker.DirectoryPath!=worker.DirectoryPath,
                "Opening a second document creates a tab with independent assets");
            await Shell.OpenFiles([path]);
            Check(Shell.Active==this && ReferenceEquals(document,originalDocument) && dirty && undo.Count==undoCount,
                "Reopening an edited project selects its original tab with its undo history intact");
            await Shell.OpenFiles([tabSource]);
            Check(Shell.Active==secondTab,"Reopening the PSD selects the existing tab");
            await Shell.CloseTab(secondTab);
            Check(Shell.Active==this && dirty,"Closing the PSD returns to the edited project");
            dirty=false;
            reopened = new EditorWindow(legacyLayerTest).Active!; reopened.liveNodePreview.IsChecked = false; reopened.Shell.Show();
            reopened.recentFiles = new RecentFiles(historyPath); reopened.RefreshRecentFilesMenu();
            reopened.recentFilesMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Tag,path)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            deadline = DateTime.UtcNow.AddSeconds(30);
            while (reopened.busy && DateTime.UtcNow < deadline) await Task.Delay(50);
            Check(!reopened.busy && reopened.projectPath == path, "Clicking a persisted recent entry opens its project in a fresh session");
            Check(reopened.document!.PromptLists.Any(p => p.Id == node.Id && p.Text == "hand\nhair\nface") && reopened.document.Connections.Any(c => c.PromptListId == node.Id && c.LayerId == source.Id), "A fresh application session restores prompts and connections from the saved project");
            Check(reopened.mode == "Nodes" && reopened.document.Layers.Count == document.Layers.Count && File.Exists(reopened.worker.Asset(source.Image)), "Loading restores graph mode, layers and embedded image assets");
            var restored = reopened.document.Layers.Where(candidate => candidate.IsImportedImage).ToList();
            Check(restored.Count == 2 && restored.All(candidate => File.Exists(reopened.worker.Asset(candidate.Image))) && !restored[^1].Visible,
                "Reopening a saved PSD-backed project restores both imported images and their visibility");
            reopened.dirty = false; reopened.Close(); reopened = null;
            Shell.Activate(); UpdateLayout();
            var originalWidth = Shell.Width; Shell.Width = Shell.MinWidth; UpdateLayout();
            Check(new FrameworkElement[] { mainMenu, saveButton, exportButton, closeWindowButton }.All(control =>
            {
                var origin = control.TranslatePoint(new Point(), this);
                return origin.X >= 0 && origin.X + control.ActualWidth <= ActualWidth;
            }), "Menus, project actions and window controls fit at minimum window width");
            Capture((FrameworkElement)Content, "minimum-width"); Shell.Width = originalWidth; UpdateLayout();
            Capture((FrameworkElement)Content, "header");
            file.IsSubmenuOpen = true; await Dispatcher.Yield(DispatcherPriority.Render); UpdateLayout();
            var popup = (Popup)file.Template.FindName("PART_Popup", file);
            Check(popup.IsOpen && popup.Placement == PlacementMode.Bottom && popup.Child.IsVisible, "File dropdown opens below its header");
            Capture((FrameworkElement)popup.Child, "file-dropdown");
            recentFilesMenu.IsSubmenuOpen = true; await Dispatcher.Yield(DispatcherPriority.Render); UpdateLayout();
            var recentPopup = (Popup)recentFilesMenu.Template.FindName("PART_Popup", recentFilesMenu);
            Check(recentPopup.IsOpen && recentPopup.Child.IsVisible, "Open Recent renders its nested submenu");
            async Task CheckModifiedTime()
            {
                var row = recentFilesMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, path));
                string expected = File.GetLastWriteTime(path).ToString("g", L.Language.Culture);
                var until = DateTime.UtcNow.AddSeconds(5);
                while (((RecentFileHeader)row.Header).Modified != expected && DateTime.UtcNow < until)
                    await Task.Delay(20);
                Check(((RecentFileHeader)row.Header).Modified == expected, "Recent project shows its current local modification time");
            }
            await CheckModifiedTime();
            recentFilesMenu.IsSubmenuOpen = false;
            File.SetLastWriteTime(path, File.GetLastWriteTime(path).AddDays(-1));
            recentFilesMenu.IsSubmenuOpen = true;
            await CheckModifiedTime();
            Capture((FrameworkElement)recentPopup.Child, "recent-dropdown");
            recentFilesMenu.IsSubmenuOpen = false;
            file.IsSubmenuOpen = false;
            L.ChangeLanguage("pl");
            Check((string)recentFilesMenu.Header == "Otwórz ostatnie", "Open Recent responds to live language changes");
            L.ChangeLanguage("en");
            Check(recentFilesMenu.Items.OfType<MenuItem>().Select(item=>item.Tag).SequenceEqual(recentFiles.Paths),
                "Open Recent contains only saved paths");
            File.WriteAllText(Path.Combine(directory, "report.json"), Json.Encode(new { status = "passed", checks }));
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(directory, "report.json"), Json.Encode(new { status = "failed", checks, error = error.ToString() }));
        }
        finally
        {
            if (reopened != null) { reopened.dirty = false; reopened.closingApproved = true; reopened.Close(); }
            dirty = false; closingApproved = true; Close();
        }
    }
}
