using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Cuttr.App.Controls;

public sealed class NodeCanvas : Grid
{
    private readonly Canvas world = new();
    private readonly Noodles noodles;
    private Document? doc;
    private readonly ScaleTransform scale = new(1, 1);
    private readonly TranslateTransform offset = new();
    private readonly Dictionary<string, Border> cards = [];
    private readonly Dictionary<string, TextBlock> previewLabels = [];
    private readonly Dictionary<string, string> activePrompts = [];
    private readonly Dictionary<string, string> previewStatuses = [];
    private Point? pan;
    private string? pending;
    private Point pointer;
    private Connection? selectedLink;
    public string? SelectedNode { get; private set; }
    public double Zoom => scale.ScaleX;
    public Point ViewOffset => new(offset.X,offset.Y);
    internal bool IsPanning => pan != null;
    internal bool HasPendingConnection => pending != null;
    public int SourceNodeCount => doc?.Layers.Count ?? 0;
    public event Action<bool>? Edited;
    public event Action<bool>? TextEdited;
    public event Action? TextEditCommitted;
    public event Action<string?>? Selected;
    public event Action? ViewChanged;
    public event Action? PreviewSelectionChanged;
    public event Action<string>? LoadPromptRequested;
    public event Action<string>? SavePromptRequested;
    public string? PreviewPrompt => SelectedNode is {} id ? activePrompts.GetValueOrDefault(id)
        ?? doc?.PromptLists.FirstOrDefault(n=>n.Id==id)?.Prompts.FirstOrDefault() : null;
    public void SetPreviewStatus(string layerId, string message)
    {
        previewStatuses[layerId]=message;
        if(previewLabels.TryGetValue(layerId,out var label))L.Set(label, "Text", message);
    }
    public void ClearPreviewStatuses()
    {
        previewStatuses.Clear();
        foreach(var label in previewLabels.Values)L.Set(label, "Text", L.Get("AWoEIc"));
    }
    public event Action<string>? Hint;
    public NodeCanvas()
    {
        Background = (Brush)Application.Current.FindResource("WindowBrush");
        ClipToBounds = true; Focusable = true;
        var transforms = new TransformGroup(); transforms.Children.Add(scale); transforms.Children.Add(offset);
        world.RenderTransform = transforms;
        world.HorizontalAlignment = HorizontalAlignment.Left; world.VerticalAlignment = VerticalAlignment.Top;
        Children.Add(world);
        noodles = new Noodles(this) { IsHitTestVisible = false, Width = 10000, Height = 10000 };
        world.Children.Add(noodles);
        PreviewMouseWheel += (_, e) =>
        {
            // Text areas retain ordinary scrolling; Ctrl+wheel always zooms the graph.
            if (Ancestor<TextBox>(e.OriginalSource as DependencyObject) != null && Keyboard.Modifiers != ModifierKeys.Control) return;
            ZoomAt(Math.Pow(1.12, e.Delta / 120.0), e.GetPosition(this)); e.Handled = true;
        };
        PreviewMouseDown += BeginMouse;
        PreviewMouseMove += MoveMouse;
        PreviewMouseUp += EndMouse;
        LostMouseCapture += (_, e) => { if (ReferenceEquals(e.OriginalSource, this)) pan = null; };
        IsVisibleChanged += (_, _) => { if (!IsVisible) CancelGesture(); };
        IsEnabledChanged += (_, _) => { if (!IsEnabled) CancelGesture(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { CancelGesture(); selectedLink = null; MarkSelection(); e.Handled = true; return; }
            if (Ancestor<TextBox>(e.OriginalSource as DependencyObject) != null) return;
            if (e.Key == Key.Delete) { DeleteSelection(); e.Handled = true; }
            if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control) { DuplicateSelection(); e.Handled = true; }
        };
        ContextMenu = new ContextMenu();
        var add = L.With(new MenuItem { }, "Header", L.Get("EXm8zb")); add.Click += (_, _) => AddPrompt(); ContextMenu.Items.Add(add);
        var arrange = L.With(new MenuItem { }, "Header", L.Get("AoYuML")); arrange.Click += (_, _) => Arrange(); ContextMenu.Items.Add(arrange);
    }
    static T? Ancestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null) { if (current is T match) return match; current = VisualTreeHelper.GetParent(current); }
        return null;
    }
    private Brush B(string key) => (Brush)FindResource(key);
    public void CancelGesture()
    {
        pan = null; pending = null;
        if (IsMouseCaptureWithin) Mouse.Capture(null);
        noodles.InvalidateVisual();
    }
    private static void Identify(DependencyObject element, string name) { L.Set(element, "AutomationName", name); AutomationProperties.SetAutomationId(element, L.InvariantText(name)); }
    public void Bind(Document document)
    {
        CancelGesture();
        doc = document;
        activePrompts.Clear();ClearPreviewStatuses();
        scale.ScaleX = scale.ScaleY = Math.Clamp(doc.GraphZoom, .15, 2.5);
        offset.X = doc.GraphX; offset.Y = doc.GraphY;
        pending = null; selectedLink = null;
        if (SelectedNode != null && !doc.Layers.Any(l => l.Id == SelectedNode) && !doc.PromptLists.Any(l => l.Id == SelectedNode)) SelectedNode = null;
        Rebuild();
    }
    public void Rebuild()
    {
        world.Children.Clear(); world.Children.Add(noodles); cards.Clear();previewLabels.Clear();
        if (doc == null) return;
        foreach (var node in doc.PromptLists) BuildPrompt(node);
        foreach (var layer in doc.Layers) BuildLayer(layer);
        noodles.InvalidateVisual(); MarkSelection();
    }
    private Border Card(string id, double x, double y, double width)
    {
        var card = new Border { Width = width, Background = B("PanelBrush"), BorderBrush = B("BorderBrush"), BorderThickness = new(1), Tag = id };
        Canvas.SetLeft(card, x); Canvas.SetTop(card, y); world.Children.Add(card); cards[id] = card;
        card.PreviewMouseDown += (_, e) =>
        {
            Select(id);
            // Headers and card backgrounds must take focus back from text editors.
            if (Ancestor<TextBox>(e.OriginalSource as DependencyObject) == null) Focus();
        };
        card.ContextMenu = NodeMenu(id);
        return card;
    }
    private ContextMenu NodeMenu(string id)
    {
        var menu = new ContextMenu();
        bool editable = doc?.PromptLists.Any(n => n.Id == id) == true;
        void Add(string label, string shortcut, Action action)
        {
            var item = L.With(L.With(new MenuItem { IsEnabled = editable }, "Header", label), "InputGestureText", shortcut);
            if (!editable)
            {
                L.Set(item, "ToolTip", L.Get("CgaFdm"));
                ToolTipService.SetShowOnDisabled(item, true);
            }
            item.Click += (_, _) => { Select(id); action(); Focus(); };
            menu.Items.Add(item);
        }
        Add(L.Get("AtcFN0"), "Ctrl+D", DuplicateSelection);
        Add(L.Get("DkV21i"), "Del", DeleteSelection);
        menu.Opened += (_, _) => Select(id);
        return menu;
    }
    private void Draggable(UIElement header, string id)
    {
        Point? start = null; double x = 0, y = 0;
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (Ancestor<Button>(e.OriginalSource as DependencyObject) != null) return;
            Select(id); start = e.GetPosition(this); x = Canvas.GetLeft(cards[id]); y = Canvas.GetTop(cards[id]); header.CaptureMouse(); e.Handled = true;
        };
        header.MouseMove += (_, e) =>
        {
            if (start is not Point origin) return;
            var now = e.GetPosition(this);
            var nx = x + (now.X - origin.X) / Zoom; var ny = y + (now.Y - origin.Y) / Zoom;
            SetPosition(id, nx, ny); noodles.InvalidateVisual(); e.Handled = true;
        };
        header.MouseLeftButtonUp += (_, e) => { if (start == null) return; start = null; header.ReleaseMouseCapture(); Edited?.Invoke(false); e.Handled = true; };
        header.LostMouseCapture += (_, _) =>
        {
            if (start != null) { start = null; Edited?.Invoke(false); }
        };
    }
    public void SetPosition(string id, double x, double y)
    {
        if (doc == null) return;
        var prompt = doc.PromptLists.FirstOrDefault(n => n.Id == id);
        if (prompt != null) { prompt.X = x; prompt.Y = y; }
        var layer = doc.Layers.FirstOrDefault(n => n.Id == id);
        if (layer != null) { layer.X = x; layer.Y = y; }
        if (cards.TryGetValue(id, out var card)) { Canvas.SetLeft(card, x); Canvas.SetTop(card, y); }
    }
    private Button Socket(string label, bool output, string id)
    {
        var button = L.With(L.With(new Button { Width = 24,Height = 24,Padding = new(0),Margin = new(0),Background = B(output ? "PromptBrush" : "AccentBrush"),Foreground = B("WindowBrush")}, "Content", SheetIcon.For("points",12)), "ToolTip", label);
        Identify(button, label);
        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (output) { pending = id; pointer = e.GetPosition(world); CaptureMouse(); Hint?.Invoke(L.Get("Bqdt6h")); }
            else if (pending != null) { Connect(pending, id); pending = null; ReleaseMouseCapture(); }
            noodles.InvalidateVisual(); e.Handled = true;
        };
        return button;
    }
    private void BuildPrompt(PromptList node)
    {
        var card = Card(node.Id, node.X, node.Y, 310);
        var content = new StackPanel(); card.Child = content;
        var header = new Grid { Height = 44, Cursor = Cursors.SizeAll };
        var title = L.With(new TextBlock { FontWeight = FontWeights.SemiBold,Margin = new(14, 0, 44, 0),VerticalAlignment = VerticalAlignment.Center,TextTrimming = TextTrimming.CharacterEllipsis,Foreground = B("PromptBrush") }, "Text", node.Name);
        header.Children.Add(title);
        var collapse = L.With(L.With(new Button { Width = 28,Height = 28,Padding = new(0),HorizontalAlignment = HorizontalAlignment.Right,Margin = new(0,0,7,0)}, "Content", node.Expanded ? "−" : "+"), "ToolTip", L.Get("D6eKUm"));
        collapse.Click += (_, _) => { node.Expanded = !node.Expanded; Rebuild(); Edited?.Invoke(false); };
        header.Children.Add(collapse);
        // Round only the header background so sockets can still extend outside the card.
        var headerBorder = new Border { Background = B("ControlBrush"), Child = header };
        content.Children.Add(headerBorder); Draggable(headerBorder, node.Id);
        var portRow = new Grid { Height = 38, Margin = new(12,0,0,0) };
        var count = L.With(new TextBlock { Foreground = B("MutedBrush"),VerticalAlignment = VerticalAlignment.Center }, "Text", L.Format("Ej8ELE", node.Prompts.Length));
        portRow.Children.Add(count);
        var socket = Socket(L.Concat(L.Get("EheZur"),node.Name), true, node.Id); socket.HorizontalAlignment = HorizontalAlignment.Right; socket.Margin = new(0,0,-12,0); portRow.Children.Add(socket); content.Children.Add(portRow);
        if (node.Expanded)
        {
            var name = L.With(L.With(new TextBox { Margin = new(12,2,12,6)}, "Text", node.Name), "ToolTip", L.Get("AijA7u")); Identify(name, L.Concat(L.Get("Bny5A4"),node.Id));
            name.TextChanged += (_, _) => { node.Name = name.Text; L.Set(title, "Text", node.Name); Identify(socket,L.Concat(L.Get("EheZur"),node.Name)); L.Set(socket, "ToolTip", L.Concat(L.Get("EheZur"),node.Name)); if(TextEdited != null)TextEdited(false);else Edited?.Invoke(false); }; content.Children.Add(name);
            name.LostKeyboardFocus += (_, _) => TextEditCommitted?.Invoke();
            var text = L.With(L.With(new TextBox { AcceptsReturn = true,AcceptsTab = false,TextWrapping = TextWrapping.Wrap,VerticalScrollBarVisibility = ScrollBarVisibility.Auto,Height = 250,Margin = new(12,0,12,8)}, "Text", node.Text), "ToolTip", L.Get("BPHyjY"));
            Identify(text, L.Concat(L.Get("CbX2Fk"),node.Id));
            text.TextChanged += (_, _) => { node.Text = text.Text; L.Set(count, "Text", L.Format("Ej8ELE", node.Prompts.Length)); if(TextEdited != null)TextEdited(true);else Edited?.Invoke(true); }; content.Children.Add(text);
            text.LostKeyboardFocus += (_, _) => TextEditCommitted?.Invoke();
            void SelectPreviewLine()
            {
                // Explicit newlines define prompts; visual wrapping does not.
                var before=text.Text[..Math.Min(text.CaretIndex,text.Text.Length)];
                var start=before.LastIndexOf('\n')+1;
                var end=text.Text.IndexOf('\n',start);if(end<0)end=text.Text.Length;
                activePrompts[node.Id]=string.Join(" ",text.Text[start..end].Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
                PreviewSelectionChanged?.Invoke();
            }
            text.SelectionChanged+=(_,_)=>SelectPreviewLine();
            text.TextChanged+=(_,_)=>SelectPreviewLine();
            var actions = new WrapPanel { Margin = new(12,0,6,12) };
            var load = SmallButton(L.Get("EZhMYq"), () => LoadPromptRequested?.Invoke(node.Id));
            var save = SmallButton(L.Get("CicDca"), () => SavePromptRequested?.Invoke(node.Id));
            L.Set(load, "ToolTip", L.Get("EDrAm7"));
            L.Set(save, "ToolTip", L.Get("CgRkse"));
            Identify(load, L.Concat(L.Get("DaqG66"),node.Id)); Identify(save, L.Concat(L.Get("CCJ62A"),node.Id));
            save.IsEnabled = node.Prompts.Length > 0;
            text.TextChanged += (_, _) => save.IsEnabled = node.Prompts.Length > 0;
            var copy = SmallButton(L.Get("AjyRkK"), () => { Select(node.Id); DuplicateSelection(); });
            var delete = SmallButton(L.Get("DQKHod"), () => { Select(node.Id); DeleteSelection(); });
            actions.Children.Add(load); actions.Children.Add(save);
            actions.Children.Add(copy); actions.Children.Add(delete); content.Children.Add(actions);
        }
    }
    private Button SmallButton(string title, Action action)
    {
        var button = L.With(new Button { Padding = new(6,5,6,5) }, "Content", title); button.Click += (_, _) => action(); return button;
    }
    private void BuildLayer(SourceLayer layer)
    {
        var card = Card(layer.Id, layer.X, layer.Y, 280);
        var stack = new StackPanel(); card.Child = stack;
        var header = new Border { Height = 44, Background = B("ControlBrush"), Cursor = Cursors.SizeAll, Padding = new(14,0,10,0), Child = L.With(new TextBlock { Foreground = B("AccentBrush"),FontWeight = FontWeights.SemiBold,VerticalAlignment = VerticalAlignment.Center }, "Text", layer.Name) };
        stack.Children.Add(header); Draggable(header, layer.Id);
        var portRow = new Grid { Height = 38 };
        var port = Socket(L.Concat(L.Get("CkOe60"),layer.Name), false, layer.Id); port.HorizontalAlignment = HorizontalAlignment.Left; port.Margin = new(-12,0,0,0); port.IsEnabled = layer.HasPixels; portRow.Children.Add(port);
        portRow.Children.Add(L.With(new TextBlock { FontSize = 10,Foreground = B("MutedBrush"),Margin = new(22,0,6,0),VerticalAlignment = VerticalAlignment.Center }, "Text", L.Format("DyhaDH", layer.Width, layer.Height))); stack.Children.Add(portRow);
        if (doc?.LayerWorkspace != true)
        {
            var cut = L.With(new CheckBox { IsChecked = layer.Cut,IsEnabled = layer.HasPixels,Margin = new(14,0,14,5) }, "Content", L.Get("AjYvnf")); Identify(cut, L.Concat(L.Get("Cho32w"),layer.Name));
            cut.Click += (_, _) => { layer.Cut = cut.IsChecked == true; Edited?.Invoke(true); }; stack.Children.Add(cut);
        }
        var preview=L.With(new TextBlock { FontSize = 11,Foreground = B("MutedBrush"),Margin = new(14,0,14,12),TextTrimming=TextTrimming.CharacterEllipsis }, "Text", previewStatuses.GetValueOrDefault(layer.Id,L.Get("AWoEIc")));
        L.Set(preview, "ToolTip", L.Get("DeW2MI"));
        previewLabels[layer.Id]=preview;stack.Children.Add(preview);
    }
    public void Select(string? id) { SelectedNode = id; selectedLink = null; MarkSelection(); Selected?.Invoke(id); }
    private void MarkSelection()
    {
        foreach (var (id, card) in cards) card.BorderBrush = B(id == SelectedNode ? "AccentBrush" : "BorderBrush");
        noodles.InvalidateVisual();
    }
    public PromptList? AddPrompt(string name = "Prompt list", string text = "")
    {
        if (doc == null) return null;
        var center = ScreenToWorld(new(Math.Max(170, ActualWidth * .35), Math.Max(80, ActualHeight * .25)));
        while (doc.PromptLists.Any(n => Math.Abs(n.X - center.X) < 40 && Math.Abs(n.Y - center.Y) < 60))
            center.Offset(40, 60);
        var node = new PromptList { Name = name, Text = text, X = center.X, Y = center.Y };
        doc.PromptLists.Add(node); Rebuild(); Select(node.Id); Edited?.Invoke(true); return node;
    }
    public IReadOnlyList<PromptList> AddPresets(IReadOnlyList<PromptPreset> presets)
    {
        if (doc == null || presets.Count == 0) return [];
        var origin = ScreenToWorld(new(40, 40));
        var nodes = presets.Select((preset, index) => new PromptList
        {
            Name = preset.Name, Text = preset.Text,
            X = origin.X + index % 3 * 350, Y = origin.Y + index / 3 * 510
        }).ToList();
        doc.PromptLists.AddRange(nodes);
        Rebuild(); Select(nodes[0].Id); Edited?.Invoke(true);
        return nodes;
    }
    public void ReplacePrompt(string id, PromptPreset preset)
    {
        var node = doc?.PromptLists.FirstOrDefault(n => n.Id == id);
        if (node == null) return;
        CancelGesture();
        node.Name = preset.Name; node.Text = preset.Text;
        activePrompts.Remove(id);
        Rebuild(); Select(id); Edited?.Invoke(true);
    }
    public void Connect(string promptId, string layerId)
    {
        if (doc == null || !doc.PromptLists.Any(n => n.Id == promptId)) return;
        var layer = doc.Layers.FirstOrDefault(n => n.Id == layerId);
        if (layer is not { HasPixels: true }) return;
        if (doc.Connections.Any(c => c.LayerId == layerId && c.PromptListId != promptId))
        { Hint?.Invoke(L.Get("Dzl7LE")); return; }
        if (!doc.Connections.Any(c => c.PromptListId == promptId && c.LayerId == layerId))
        {
            doc.Connections.Add(new() { PromptListId = promptId, LayerId = layerId }); layer.Cut = true;
            Rebuild(); Edited?.Invoke(true); Hint?.Invoke(L.Get("EjJNOS"));
        }
    }
    public void DeleteSelection()
    {
        if (doc == null) return;
        if (selectedLink != null) { doc.Connections.Remove(selectedLink); selectedLink = null; Edited?.Invoke(true); noodles.InvalidateVisual(); return; }
        var node = doc.PromptLists.FirstOrDefault(n => n.Id == SelectedNode);
        if (node == null) { Hint?.Invoke(L.Get("Bdwx4w")); return; }
        CancelGesture(); doc.PromptLists.Remove(node); doc.Connections.RemoveAll(c => c.PromptListId == node.Id); activePrompts.Remove(node.Id); SelectedNode = null; Rebuild(); Focus(); Edited?.Invoke(true); Selected?.Invoke(null);
    }
    public void DuplicateSelection()
    {
        if (doc == null) return;
        var source = doc.PromptLists.FirstOrDefault(n => n.Id == SelectedNode);
        if (source == null) return;
        var copy = new PromptList { Name = source.Name + " copy", Text = source.Text, X = source.X + 40, Y = source.Y + 60, Expanded = source.Expanded };
        CancelGesture(); doc.PromptLists.Add(copy); Rebuild(); Select(copy.Id); Focus(); Edited?.Invoke(true);
    }
    public void Arrange()
    {
        if (doc == null) return;
        double y = 40;
        foreach (var node in doc.PromptLists) { node.X = 40; node.Y = y; y += node.Expanded ? 455 : 120; }
        for (int i = 0; i < doc.Layers.Count; i++) { doc.Layers[i].X = 550; doc.Layers[i].Y = 40 + i * 180; }
        Rebuild(); Fit(); Edited?.Invoke(false);
    }
    public void Fit()
    {
        if (cards.Count == 0) return;
        UpdateLayout();
        double left = cards.Values.Min(c => Canvas.GetLeft(c)), top = cards.Values.Min(c => Canvas.GetTop(c));
        double right = cards.Values.Max(c => Canvas.GetLeft(c) + c.ActualWidth), bottom = cards.Values.Max(c => Canvas.GetTop(c) + c.ActualHeight);
        scale.ScaleX = scale.ScaleY = Math.Clamp(Math.Min((ActualWidth-100) / Math.Max(1,right-left), (ActualHeight-80) / Math.Max(1,bottom-top)), .15, 1.2);
        offset.X = (ActualWidth - (right-left)*Zoom)/2 - left*Zoom; offset.Y = (ActualHeight-(bottom-top)*Zoom)/2-top*Zoom;
        SaveView();
    }
    public void ZoomBy(double factor) => ZoomAt(factor, new(ActualWidth/2,ActualHeight/2));
    public void ZoomAt(double factor, Point anchor)
    {
        var point = ScreenToWorld(anchor);
        scale.ScaleX = scale.ScaleY = Math.Clamp(Zoom * factor, .15, 2.5);
        offset.X = anchor.X - point.X * Zoom; offset.Y = anchor.Y - point.Y * Zoom; SaveView();
    }
    private Point ScreenToWorld(Point p) => new((p.X-offset.X)/Zoom, (p.Y-offset.Y)/Zoom);
    public void PanBy(double x,double y) {offset.X+=x;offset.Y+=y;SaveView();}
    private void SaveView()
    {
        if (doc != null) { doc.GraphZoom = Zoom; doc.GraphX = offset.X; doc.GraphY = offset.Y; }
        ViewChanged?.Invoke();
    }
    private void BeginMouse(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space)))
        { pan = e.GetPosition(this); CaptureMouse(); e.Handled = true; return; }
        if (e.ChangedButton != MouseButton.Left || Ancestor<Border>(e.OriginalSource as DependencyObject) is { Tag: string }) return;
        if (Ancestor<TextBox>(e.OriginalSource as DependencyObject) != null || Ancestor<Button>(e.OriginalSource as DependencyObject) != null) return;
        var p = e.GetPosition(world);
        var edge = doc?.Connections.LastOrDefault(c => Curve(c)?.StrokeContains(new Pen(Brushes.Black, 14/Zoom),p) == true);
        if (edge != null)
        {
            selectedLink = edge; SelectedNode = null; MarkSelection(); Selected?.Invoke(null); Focus();
            if (Keyboard.Modifiers == ModifierKeys.Alt) DeleteSelection();
            else Hint?.Invoke(L.Get("AE72hk"));
            e.Handled = true;
        }
        else if (ReferenceEquals(e.OriginalSource, this) || ReferenceEquals(e.OriginalSource, world))
        { Select(null); pan = e.GetPosition(this); CaptureMouse(); Focus(); e.Handled = true; }
    }
    private void MoveMouse(object sender, MouseEventArgs e)
    {
        if (pan is Point previous)
        {
            var now = e.GetPosition(this); PanBy(now.X-previous.X,now.Y-previous.Y); pan=now; e.Handled=true;
        }
        if (pending != null) { pointer=e.GetPosition(world); noodles.InvalidateVisual(); }
    }
    private void EndMouse(object sender, MouseButtonEventArgs e)
    {
        if (pan != null) { pan=null; ReleaseMouseCapture(); Edited?.Invoke(false); }
        if (pending != null && doc != null)
        {
            var p=e.GetPosition(world);
            var target=doc.Layers.FirstOrDefault(l => (new Point(l.X,l.Y+63)-p).Length<26/Zoom);
            if (target != null) { var from=pending; pending=null; Connect(from,target.Id); }
            ReleaseMouseCapture(); noodles.InvalidateVisual();
        }
    }
    private PathGeometry? Curve(Connection c)
    {
        var from=doc?.PromptLists.FirstOrDefault(n=>n.Id==c.PromptListId); var to=doc?.Layers.FirstOrDefault(n=>n.Id==c.LayerId);
        return from==null || to==null ? null : CreateCurve(new(from.X+310,from.Y+63),new(to.X,to.Y+63));
    }
    // Adapted directly from TracerLab's LayerConnectionCanvas.CreateCurve.
    internal static PathGeometry CreateCurve(Point start, Point end)
    {
        double bend = Math.Max(40, Math.Max(Math.Abs(end.X-start.X)*.5, Math.Abs(end.Y-start.Y)*.35));
        BezierSegment segment=new(new(start.X+bend,start.Y),new(end.X-bend,end.Y),end,true);
        return new PathGeometry([new PathFigure(start,[segment],false)]);
    }
    private sealed class Noodles(NodeCanvas owner) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            if (owner.doc == null) return;
            foreach(var c in owner.doc.Connections)
                if(owner.Curve(c) is { } curve) dc.DrawGeometry(null,new Pen(owner.B(c==owner.selectedLink?"AccentBrush":"PromptBrush"),c==owner.selectedLink?3.5:2),curve);
            if(owner.pending != null && owner.doc.PromptLists.FirstOrDefault(n=>n.Id==owner.pending) is { } node)
                dc.DrawGeometry(null,new Pen(owner.B("AccentBrush"),2),CreateCurve(new(node.X+310,node.Y+63),owner.pointer));
        }
    }
}
