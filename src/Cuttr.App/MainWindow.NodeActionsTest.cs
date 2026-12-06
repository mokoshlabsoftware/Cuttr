using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunNodeActionsTest()
    {
        var directory = Path.Combine(App.Artifacts, "node-actions-test");
        Directory.CreateDirectory(directory);
        var checks = new List<string>();
        void Check(bool value, string label)
        {
            if (!value) throw new InvalidOperationException(label);
            checks.Add(label);
        }
        IEnumerable<DependencyObject> Walk(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                yield return child;
                foreach (var nested in Walk(child)) yield return nested;
            }
        }
        try
        {
            var canvas = new NodeCanvas(); Content = canvas;
            var first = new PromptList { Name = "Body parts", Text = "head\nleft arm", X = 40, Y = 40 };
            var second = new PromptList { Name = "Details", Text = "eye", X = 390, Y = 40, Expanded = false };
            var source = new SourceLayer { Id = "source", Name = "Character", X = 740, Y = 40, HasPixels = true, Width = 512, Height = 512 };
            var model = new Document { PromptLists = [first, second], Layers = [source], Connections = [new() { PromptListId = first.Id, LayerId = source.Id }] };
            canvas.Bind(model);
            int edits = 0; canvas.Edited += _ => edits++;
            UpdateLayout(); await Dispatcher.Yield(DispatcherPriority.Render);
            Border Card(string id) => Walk(canvas).OfType<Border>().Single(b => Equals(b.Tag, id));
            MenuItem Action(string id, string name) => Card(id).ContextMenu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, name));
            KeyEventArgs Delete(UIElement target)
            {
                var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), Environment.TickCount, Key.Delete) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                target.RaiseEvent(args); return args;
            }
            void ClickHeader(string id, MouseButton button = MouseButton.Left)
            {
                var header = (UIElement)((StackPanel)Card(id).Child).Children[0];
                header.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, button) { RoutedEvent = UIElement.PreviewMouseDownEvent });
            }
            var editor = Walk(Card(first.Id)).OfType<TextBox>().Last();
            editor.Focus();
            Check(editor.IsKeyboardFocused && !Delete(editor).Handled && model.PromptLists.Count == 2, "Delete in the text editor is left to text editing");
            ClickHeader(second.Id, MouseButton.Right);
            Check(canvas.IsKeyboardFocused && canvas.SelectedNode == second.Id, "Right-clicking another node selects it and restores graph keyboard focus");
            Action(second.Id, "Duplicate node").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var copy = model.PromptLists.Single(n => n.Id == canvas.SelectedNode);
            Check(copy.Id != second.Id && copy.Name == "Details copy" && copy.Text == second.Text && !copy.Expanded && copy.X != second.X && copy.Y != second.Y, "Collapsed node menu duplicates content with a fresh ID and offset position");
            Check(canvas.IsKeyboardFocused && model.Connections.Count == 1 && edits == 1, "Duplication preserves existing connections and keyboard focus and records one edit");
            Check(Delete(canvas).Handled && model.PromptLists.Count == 2 && canvas.SelectedNode == null, "Delete key removes the newly duplicated node");
            UpdateLayout();
            editor = Walk(Card(second.Id)).OfType<TextBox>().FirstOrDefault() ?? Walk(Card(first.Id)).OfType<TextBox>().Last();
            editor.Focus(); ClickHeader(first.Id);
            Check(canvas.IsKeyboardFocused && canvas.SelectedNode == first.Id, "Left-clicking a header returns focus from the prompt editor");
            Check(Delete(canvas).Handled && !model.PromptLists.Contains(first) && model.Connections.Count == 0, "Delete after a header click removes the node and its connections");
            // A node menu must target its own card even if a different selection was made.
            canvas.Select(source.Id);
            Action(second.Id, "Delete node").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(model.PromptLists.Count == 0 && edits == 4, "Delete menu targets its node and records the edit");
            Check(Card(source.Id).ContextMenu.Items.OfType<MenuItem>().All(m => !m.IsEnabled), "Protected PSD source actions are disabled");
            canvas.Select(source.Id); Delete(canvas); canvas.DuplicateSelection();
            Check(model.Layers.Count == 1 && model.PromptLists.Count == 0 && edits == 4, "Shortcuts preserve protected PSD source nodes");
            Check(canvas.ContextMenu.Items.OfType<MenuItem>().Select(m => m.Header).SequenceEqual(new[] { "New prompt list", "Arrange nodes" }), "Empty canvas retains its canvas actions");
            model.PromptLists.AddRange([first, second]); canvas.Rebuild(); UpdateLayout();
            // Sample rendered corner alpha: a square header would fill the inset corner.
            foreach (var node in new[] { first.Id, second.Id, source.Id })
            {
                var header = (FrameworkElement)((StackPanel)Card(node).Child).Children[0];
                var bitmap = new RenderTargetBitmap((int)header.ActualWidth, (int)header.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(header);
                byte[] pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4]; bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
                Check(pixels[3] == 0 && pixels[(bitmap.PixelWidth - 1) * 4 + 3] == 0 && pixels[20 * 4 + 3] == 255, "Header corners render rounded: " + node);
            }
            var capture = new RenderTargetBitmap((int)canvas.ActualWidth, (int)canvas.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            capture.Render(canvas);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(capture));
            using (var file = File.Create(Path.Combine(directory, "nodes.png"))) encoder.Save(file);
            File.WriteAllText(Path.Combine(directory, "report.json"), Json.Encode(new { status = "passed", checks }));
        }
        catch (Exception error) { File.WriteAllText(Path.Combine(directory, "report.json"), Json.Encode(new { status = "failed", checks, error = error.ToString() })); }
        finally { dirty = false; closingApproved = true; Close(); }
    }
}
