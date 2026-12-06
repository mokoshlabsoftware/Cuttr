using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Cuttr.App.Controls;

internal sealed class RecipeGraph : ScrollViewer
{
    private const double CardWidth=196, HeaderHeight=40, RowHeight=30, GapX=62, GapY=24, Pad=22;
    private sealed class Card(RecipeTarget target)
    {
        internal readonly RecipeTarget Target=target;
        internal readonly List<RecipeStep> Rows=[];
        internal readonly List<Card> Children=[];
        internal Border Frame=null!;
        internal int Depth;
        internal double Top, Left, Span;
        internal double Height=>HeaderHeight+Rows.Count*RowHeight+2;
    }
    private sealed record Edge(Card Parent,Card Child,RecipeStep? Outlet);
    private readonly Dictionary<string,Card> cards=[];
    private readonly List<Edge> edges=[];
    private readonly Dictionary<RecipeStep,Button> stepButtons=[];
    private readonly Canvas scene=new(){Background=Brushes.Transparent};
    private readonly ScaleTransform scale=new(1,1);
    private Point? pan;
    internal RecipeTarget? Target {get; private set;}
    internal RecipeStep? Step {get; private set;}
    internal event Action? SelectionChanged;
    internal int ConnectionCount=>edges.Count;
    internal int StepCount=>stepButtons.Count;
    internal RecipeGraph()
    {
        HorizontalScrollBarVisibility=VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        HorizontalContentAlignment=HorizontalAlignment.Center; VerticalContentAlignment=VerticalAlignment.Top;
        scene.LayoutTransform=scale;Content=scene;
        SetResourceReference(BackgroundProperty,"WindowBrush");
        PreviewMouseWheel+=(_,e)=>{
            if(Keyboard.Modifiers!=ModifierKeys.Control)return;
            ZoomBy(Math.Pow(1.15,e.Delta/120d));e.Handled=true;
        };
        PreviewMouseDown+=(_,e)=>{
            if(e.ChangedButton!=MouseButton.Middle && !(e.ChangedButton==MouseButton.Left &&
                (e.OriginalSource==scene || Keyboard.IsKeyDown(Key.Space))))return;
            pan=e.GetPosition(this);CaptureMouse();Cursor=Cursors.ScrollAll;e.Handled=true;
        };
        PreviewMouseMove+=(_,e)=>{
            if(pan is not Point previous)return;
            var now=e.GetPosition(this);
            ScrollToHorizontalOffset(HorizontalOffset+previous.X-now.X);
            ScrollToVerticalOffset(VerticalOffset+previous.Y-now.Y);
            pan=now;e.Handled=true;
        };
        PreviewMouseUp+=(_,e)=>{if(pan!=null){ReleaseMouseCapture();e.Handled=true;}};
        LostMouseCapture+=(_,_)=>{pan=null;Cursor=null;};
    }
    internal void ZoomBy(double factor)
    {
        double old=scale.ScaleX, zoom=Math.Clamp(old*factor,.18,2);
        var x=(HorizontalOffset+ViewportWidth/2)*zoom/old-ViewportWidth/2;
        var y=(VerticalOffset+ViewportHeight/2)*zoom/old-ViewportHeight/2;
        scale.ScaleX=scale.ScaleY=zoom;UpdateLayout();
        ScrollToHorizontalOffset(x);ScrollToVerticalOffset(y);
    }
    internal void Fit()
    {
        if(cards.Count==0)return;
        scale.ScaleX=scale.ScaleY=Math.Clamp(Math.Min((ActualWidth-8)/scene.Width,(ActualHeight-8)/scene.Height),.1,1);
        ScrollToHome();
    }

    internal void Bind(IReadOnlyList<RecipeStep> steps,RecipeTarget? emptyRoot,string? selection,RecipeStep? selectedStep)
    {
        cards.Clear();edges.Clear();stepButtons.Clear();scene.Children.Clear();
        Card Get(RecipeTarget t)
        {
            if(!cards.TryGetValue(t.Id,out var card))cards.Add(t.Id,card=new Card(t));
            return card;
        }
        void Link(Card parent,Card child,RecipeStep? outlet)
        {
            if(parent==child)return;
            edges.Add(new(parent,child,outlet));
        }
        var folders=steps.Where(s=>s.Target.Kind=="folder").Select(s=>s.Target.Id).ToHashSet();
        foreach(var s in steps)
        {
            var owner=Get(s.Target);
            if(s.Operation is "mergeIslands" or "mergeDown")
            {
                var merged=Get(s.Outputs[0]);
                foreach(var input in s.Inputs)Link(Get(input),merged,null);
                merged.Rows.Add(s);continue;
            }
            if(s.Target.OwnerId is {} id && cards.TryGetValue(id,out var parent) && !edges.Any(e=>e.Child==owner))
                Link(parent,owner,null);
            owner.Rows.Add(s);
            var origin=owner;
            if(s.BranchId is {} branch && folders.Contains(branch))
            {
                origin=Get(steps.First(f=>f.Target.Id==branch).Target);
                Link(owner,origin,s);
            }
            foreach(var output in s.Outputs)Link(origin,Get(output),origin==owner?s:null);
        }
        if(cards.Count==0 && emptyRoot!=null)Get(emptyRoot);
        if(cards.Count==0)
        {
            scene.Width=320;scene.Height=80;
            var message=new TextBlock{Text=L.Get("BvSXHx"),Margin=new(Pad)};
            message.SetResourceReference(TextBlock.ForegroundProperty,"MutedBrush");scene.Children.Add(message);
            Target=null;Step=null;SelectionChanged?.Invoke();return;
        }
        LayoutCards();
        foreach(var edge in edges)DrawEdge(edge);
        var numbers=steps.Select((s,i)=>(s,i)).ToDictionary(x=>x.s,x=>x.i+1);
        foreach(var card in cards.Values)DrawCard(card,numbers);
        SelectTarget(selection!=null && cards.ContainsKey(selection)?selection:cards.Keys.First(),selectedStep);
        // Wide or deep trees can place the source outside the initial viewport.
        // Bring the selected node into view after the scroll extents are measured.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>{
            if(IsVisible && Target!=null && cards.TryGetValue(Target.Id,out var current))current.Frame.BringIntoView();
        }));
    }

    private void LayoutCards()
    {
        var outgoing=edges.ToLookup(e=>e.Parent);
        var incoming=edges.ToLookup(e=>e.Child);
        var remaining=cards.Values.ToDictionary(c=>c,c=>incoming[c].Count());
        var roots=cards.Values.Where(c=>remaining[c]==0).ToList();
        var queue=new Queue<Card>(roots);
        var ordered=new List<Card>();
        while(queue.TryDequeue(out var card))
        {
            ordered.Add(card);
            foreach(var edge in outgoing[card])
            {
                edge.Child.Depth=Math.Max(edge.Child.Depth,card.Depth+1);
                if(--remaining[edge.Child]==0)
                {
                    // The deepest input owns the merged card's layout. Every input keeps its noodle.
                    incoming[edge.Child].MaxBy(e=>e.Parent.Depth)!.Parent.Children.Add(edge.Child);
                    queue.Enqueue(edge.Child);
                }
            }
        }
        foreach(var c in cards.Values.Except(ordered)){roots.Add(c);ordered.Add(c);}
        for(int i=ordered.Count-1;i>=0;i--)
        {
            var c=ordered[i];
            c.Span=Math.Max(c.Height,c.Children.Sum(x=>x.Span)+GapY*Math.Max(0,c.Children.Count-1));
        }
        double start=Pad;
        foreach(var root in roots){root.Top=start;start+=root.Span+GapY;}
        foreach(var c in ordered)
        {
            double y=c.Top+(c.Span-c.Children.Sum(x=>x.Span)-GapY*Math.Max(0,c.Children.Count-1))/2;
            foreach(var child in c.Children){child.Top=y;y+=child.Span+GapY;}
            c.Top+=(c.Span-c.Height)/2;
            c.Left=Pad+c.Depth*(CardWidth+GapX);
        }
        scene.Width=ordered.Max(c=>c.Left)+CardWidth+Pad;
        scene.Height=ordered.Max(c=>c.Top+c.Height)+Pad;
    }
    private void DrawEdge(Edge edge)
    {
        var from=edge.Parent;var to=edge.Child;
        double outlet=edge.Outlet==null?HeaderHeight/2:HeaderHeight+(from.Rows.IndexOf(edge.Outlet)+.5)*RowHeight;
        var start=new Point(from.Left+CardWidth,from.Top+outlet);
        var end=new Point(to.Left,to.Top+HeaderHeight/2);
        var wire=new Path{Data=NodeCanvas.CreateCurve(start,end),StrokeThickness=2,IsHitTestVisible=false};
        wire.SetResourceReference(Shape.StrokeProperty,"MutedBrush");scene.Children.Add(wire);
        foreach(var p in new[]{start,end})
        {
            var port=new Ellipse{Width=7,Height=7,IsHitTestVisible=false};
            port.SetResourceReference(Shape.FillProperty,"TextBrush");Canvas.SetLeft(port,p.X-3.5);
            Canvas.SetTop(port,p.Y-3.5);Panel.SetZIndex(port,2);scene.Children.Add(port);
        }
    }
    private void DrawCard(Card c,Dictionary<RecipeStep,int> numbers)
    {
        var rows=new StackPanel();
        string icon=c.Target.Kind switch{"folder" or "group"=>"folder","reconstruction"=>"filler",_=>"workingLayers"};
        Button Row(string glyph,string label,bool header,Action click)
        {
            var content=InverseSurface.UseInk(new DockPanel());
            content.Children.Add(SheetIcon.For(glyph,header?18:13));
            var text=new TextBlock{Text=label,Margin=new(8,0,0,0),VerticalAlignment=VerticalAlignment.Center,
                FontWeight=header?FontWeights.SemiBold:FontWeights.Normal,FontSize=header?13:11,TextTrimming=TextTrimming.CharacterEllipsis};
            content.Children.Add(text);
            var button=new Button{Content=content,Padding=new(10,0,8,0),ToolTip=label,Height=header?HeaderHeight:RowHeight,
                HorizontalContentAlignment=HorizontalAlignment.Stretch};
            button.SetResourceReference(BackgroundProperty,header?"ControlBrush":"PanelBrush");
            AutomationProperties.SetName(button,label);button.Click+=(_,_)=>click();
            rows.Children.Add(button);return button;
        }
        Row(icon,c.Target.Name,true,()=>SelectTarget(c.Target.Id,null));
        foreach(var step in c.Rows)
        {
            string title=MainWindow.RecipeOperation(step);
            string label=numbers[step]+". "+(step.Operation=="add" && step.Effect is {} added
                ? MainWindow.EffectTitle(added.Kind) : title+(step.Effect is {} fx?" · "+MainWindow.EffectTitle(fx.Kind):""));
            stepButtons[step]=Row(step.Effect!=null?"effects":step.Operation.StartsWith("merge")?"merge":"scissors",
                label,false,()=>SelectTarget(c.Target.Id,step));
        }
        c.Frame=new Border{Child=rows,Width=CardWidth,BorderThickness=new(1)};
        Canvas.SetLeft(c.Frame,c.Left);Canvas.SetTop(c.Frame,c.Top);Panel.SetZIndex(c.Frame,1);scene.Children.Add(c.Frame);
    }
    internal void SelectTarget(string id,RecipeStep? step)
    {
        if(!cards.TryGetValue(id,out var card))return;
        if(Step!=null && stepButtons.TryGetValue(Step,out var old))old.SetResourceReference(BackgroundProperty,"PanelBrush");
        Target=card.Target;Step=step!=null && card.Rows.Contains(step)?step:null;
        foreach(var c in cards.Values)c.Frame.SetResourceReference(Border.BorderBrushProperty,c==card?"TextBrush":"BorderBrush");
        if(Step!=null)stepButtons[Step].SetResourceReference(BackgroundProperty,"HoverBrush");
        SelectionChanged?.Invoke();
    }
}
