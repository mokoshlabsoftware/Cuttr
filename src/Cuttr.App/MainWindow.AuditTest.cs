using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunAuditTest()
    {
        var folder = Path.Combine(App.Artifacts, "ui-audit");
        Directory.CreateDirectory(folder);
        File.Delete(Path.Combine(folder, "report.json"));
        var checks = new List<string>();
        void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException(label);
            checks.Add(label);
            File.WriteAllLines(Path.Combine(folder, "steps.log"), checks);
        }
        IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                yield return child;
                foreach (var nested in Descendants(child)) yield return nested;
            }
        }
        void BeginConnection(string name)
        {
            var socket = Descendants(graph).OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Output: " + name);
            socket.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
        }
        try
        {
            await OpenPath(Path.Combine(App.Root,"tests","fixtures","grouped.psd"));
            var preview = document!.SourcePreview;
            Check(preview != null && document.SourcePsd != null, "Complex PSD uses a composited source preview");
            var group = document.Layers.Single(l=>l.Name=="Folder");
            await SetSourceVisibility(group,false);
            Check(!group.Visible && document.Layers.Single(l=>l.Name=="Part").Visible && document.SourcePreview!=preview, "Folder toggle recomposites without hiding its child setting");
            Undo();
            Check(document.SourcePreview==preview && document.Layers.Single(l=>l.Name=="Folder").Visible, "Undo restores source visibility and its matching preview");
            Redo();
            await SaveTo(Path.Combine(folder,"grouped.cuttr"));
            await OpenPath(Path.Combine(folder,"grouped.cuttr"));
            Check(document.SourcePsd!=null && File.Exists(worker.Asset(document.SourcePsd)) && !document.Layers.Single(l=>l.Name=="Folder").Visible, "Complex source and preview survive portable save and reload");
            await OpenPath(App.LegacyExample("example.cuttr"));
            Check(document?.Results.Where(r=>!r.IsUnlabeled).Select(r=>r.CacheKey).Distinct().Count() == 53, "Prepared project passes stricter validation");
            SetMode("Output");
            selectedOutputId = document!.Outputs[0].Id;
            showMask = true;
            filter.Text = "no matching rows";
            collapsedGroups.Add(document.Layers[0].Id);
            dirty = false;
            await OpenPath(App.LegacyExample("example.cuttr"));
            SetMode("Output");
            Check(!showMask && filter.Text == "" && collapsedGroups.Count == 0 && layerList.Items.Count > 5, "Opening a project resets filters, folders and mask view");
            SetMode("Nodes");
            await Dispatcher.Yield(DispatcherPriority.Render);
            var node = document.PromptLists[0];
            graph.Select(node.Id);
            var editor = Descendants(graph).OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == "Prompts: " + node.Id);
            editor.Text += "\naudit additional part";
            Check(Descendants(inspector).OfType<TextBlock>().Any(t => t.Text.StartsWith("13 prompts")), "Prompt inspector updates while editing");
            BeginConnection(node.Name);
            Check(graph.HasPendingConnection && graph.IsMouseCaptured, "Starting a connection captures the graph");
            graph.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Check(!graph.HasPendingConnection && !graph.IsMouseCaptured, "Escape releases pending connection and mouse capture");
            BeginConnection(node.Name);
            SetMode("Source");
            Check(!graph.HasPendingConnection && !graph.IsMouseCaptured, "Changing modes cancels a pending connection");
            SetMode("Nodes");
            graph.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Middle) { RoutedEvent = UIElement.PreviewMouseDownEvent });
            Check(graph.IsPanning, "Middle mouse starts graph pan");
            Mouse.Capture(null);
            Check(!graph.IsPanning, "Losing mouse capture ends graph pan");
            graph.Select(document.Layers[0].Id);
            document.Threshold = .01;
            RefreshInspector();
            var slider = Descendants(inspector).OfType<Slider>().Single();
            Check(slider.Value == .01, "Threshold control represents the entire saved range");
            var bad = Path.Combine(folder, "invalid.cuttr");
            File.WriteAllText(bad, "invalid archive");
            var prior = document;
            dirty = false;
            bool rejected = false;
            try { await OpenPath(bad); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected && ReferenceEquals(document, prior) && !busy, "Failed open preserves document and restores enabled controls");
            SetMode("Source");
            var zoom = imageCanvas.Zoom;
            try { imageCanvas.SetImages([new ImageItem(Path.Combine(folder, "missing.png"), new Rect(0, 0, 20, 20))], 20, 20); await imageCanvas.WaitForImagesAsync(); }
            catch (FileNotFoundException) { }
            imageCanvas.InvalidateVisual();
            await Dispatcher.Yield(DispatcherPriority.Render);
            Check(imageCanvas.Zoom == zoom, "Failed image decode leaves the existing preview renderable");
            dirty = false;
            await OpenPath(App.LegacyExample("example.cuttr"));
            SetMode("Nodes");
            Width = MinWidth;
            await Task.Delay(150);
            await Dispatcher.Yield(DispatcherPriority.Render);
            Check(nodeActions.Children.Cast<FrameworkElement>().All(c => c.TranslatePoint(new Point(c.ActualWidth, c.ActualHeight), center).X <= center.ActualWidth + 1), "All node toolbar controls fit at minimum window width");
            Width = 1420;
            graph.Fit();
            await Dispatcher.Yield(DispatcherPriority.Render);
            var surface = (FrameworkElement)Content;
            var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(Path.Combine(folder, "nodes.png"))) encoder.Save(file);
            File.WriteAllText(Path.Combine(folder, "report.json"), Json.Encode(new { status = "passed", checks }));
            status.Text = $"Audit passed · {checks.Count} checks";
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(folder, "report.json"), Json.Encode(new { status = "failed", checks, error = error.ToString() }));
            status.Text = "Audit failed: " + error.Message;
        }
        finally { dirty = false; closingApproved = true; Close(); }
    }
}
