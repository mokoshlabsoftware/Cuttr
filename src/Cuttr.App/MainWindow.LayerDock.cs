using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Cuttr.App;

public partial class MainWindow
{
    private const double CompactLayerListWidth=165;
    private const double FoldedLayerListScale=1.5;
    private readonly UniformGrid layerOrderViews = new() { Columns=2, Margin=new(10,0,10,7) };
    private readonly RadioButton creationLayersView = new() { GroupName="LayerOrder" };
    private readonly RadioButton stackLayersView = new() { GroupName="LayerOrder" };
    private readonly Border layersPanel = new() { MinWidth=CompactLayerListWidth, MinHeight=180, BorderThickness=new(1) };
    private readonly Canvas floatingPanels = new();
    private readonly TabControl inspectorTabs = new();
    private readonly StackPanel curveEditor = new();
    private readonly Border layerDockHint = new() { IsHitTestVisible=false, BorderThickness=new(2), Visibility=Visibility.Collapsed };
    private Grid panelWorkspace = null!;
    private ColumnDefinition inspectorColumn = null!;
    private TabItem? layersTab;
    private TabItem inspectorTab = null!, curveEditorTab = null!;
    private string layerDock = "Floating";
    private double layerFloatWidth=CompactLayerListWidth, layerFloatHeight=540, layerFloatX=16, layerFloatY=16;
    private double panelDragX, panelDragY;
    private bool panelDragging;
    private readonly ToggleButton hideLayerGuides = new();
    private readonly List<Button> layerEditButtons = [];
    private static string PanelLayoutPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Cuttr","layers-layout.json");

    private Button LayerIcon(string glyph,string tooltip,Action action)
    {
        var button=Button(glyph,action,tooltip);
        button.Style=(Style)FindResource("LayerActionButtonStyle");
        if(glyph.Length>0)button.Content=Controls.SheetIcon.For(glyph switch
        {
            "⇥"=>"dock","×"=>"close","↑"=>"up","↓"=>"down","←" or "→"=>"right","◆" or "◇"=>"isolate",
            "O" or "✎"=>"outline","F"=>"filler","fx"=>"effects","⚙"=>"settings","?"=>"help","⋯"=>"more","✓"=>"check",
            AppIcons.FolderClosed=>"folder",AppIcons.FolderOpen=>"openFolder",AppIcons.Delete=>"delete",
            AppIcons.Folded=>"right",AppIcons.Expanded=>"down",_=>glyph
        });
        if(glyph=="◇")button.Foreground=B("MutedBrush");
        button.BorderThickness=new(0);
        Identify(button,tooltip);
        return button;
    }

    // The drag handle and completion rules follow TracerLab's workspace panels.
    private Thumb LayerDragHandle(string title)
    {
        var border=new FrameworkElementFactory(typeof(Border));
        border.SetResourceReference(Border.BackgroundProperty,"PanelBrush");
        border.SetValue(Border.PaddingProperty,new Thickness(10,0,8,0));
        var text=new FrameworkElementFactory(typeof(TextBlock));
        L.SetFactory(text,TextBlock.TextProperty,title);
        text.SetValue(TextBlock.FontSizeProperty,12d);
        text.SetValue(TextBlock.VerticalAlignmentProperty,VerticalAlignment.Center);
        text.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);
        text.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
        var strip=new FrameworkElementFactory(typeof(StackPanel));strip.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
        strip.AppendChild(text);var grip=new FrameworkElementFactory(typeof(Controls.SheetIcon));
        grip.SetValue(Controls.SheetIcon.KindProperty,"grip");grip.SetValue(FrameworkElement.WidthProperty,12d);grip.SetValue(FrameworkElement.HeightProperty,12d);
        grip.SetValue(FrameworkElement.MarginProperty,new Thickness(5,0,0,0));strip.AppendChild(grip);border.AppendChild(strip);
        var thumb=L.With(new Thumb { Height=34,Cursor=Cursors.SizeAll,Template=new ControlTemplate(typeof(Thumb)){VisualTree=border} }, "ToolTip", L.Get("AXWrJy"));
        Identify(thumb,L.Get("AKwvsA"));
        thumb.DragStarted+=(_,_)=>{panelDragX=panelDragY=0;panelDragging=true;};
        thumb.DragDelta+=(_,e)=>
        {
            panelDragX+=e.HorizontalChange;panelDragY+=e.VerticalChange;
            if(layerDock=="Floating")MoveLayerPanel(e.HorizontalChange,e.VerticalChange);
            var pointer=Mouse.GetPosition(panelWorkspace);
            layerDockHint.Visibility=pointer.X>panelWorkspace.ActualWidth-320?Visibility.Visible:Visibility.Collapsed;
        };
        thumb.DragCompleted+=(_,e)=>
        {
            panelDragging=false;layerDockHint.Visibility=Visibility.Collapsed;
            if(e.Canceled)return;
            var pointer=Mouse.GetPosition(panelWorkspace);
            bool moved=Math.Abs(panelDragX)>=SystemParameters.MinimumHorizontalDragDistance || Math.Abs(panelDragY)>=SystemParameters.MinimumVerticalDragDistance;
            if(!moved)return;
            if(pointer.X>panelWorkspace.ActualWidth-320)DockLayers("Inspector");
            else if(pointer.X<42)DockLayers("Left");
            else if(layerDock!="Floating"){layerFloatX=pointer.X-35;layerFloatY=pointer.Y-17;DockLayers("Floating");}
            SaveLayerPanelLayout();
        };
        return thumb;
    }

    private void BuildLayersWorkspace(Grid workspace,Grid root)
    {
        panelWorkspace=workspace;
        var leftSplitter=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,Background=B("BorderBrush")};Grid.SetColumn(leftSplitter,1);workspace.Children.Add(leftSplitter);

        // Keep the inspector entirely below the navigation controls. This gives
        // the canvas buttons their own row instead of visually placing them in
        // the inspector header.
        var inspectorOverlay=new Grid();
        inspectorOverlay.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        inspectorOverlay.ColumnDefinitions.Add(new(){Width=new GridLength(5)});
        inspectorColumn=new(){Width=new GridLength(305),MinWidth=260};
        inspectorOverlay.ColumnDefinitions.Add(inspectorColumn);
        Grid.SetRow(inspectorOverlay,2);Panel.SetZIndex(inspectorOverlay,30);root.Children.Add(inspectorOverlay);
        var inspectorSplitter=new GridSplitter{Width=5,HorizontalAlignment=HorizontalAlignment.Stretch,Background=B("BorderBrush")};Grid.SetColumn(inspectorSplitter,1);inspectorOverlay.Children.Add(inspectorSplitter);
        inspectorTabs.Background=B("PanelBrush");inspectorTabs.BorderThickness=new(0);inspectorTabs.Foreground=B("TextBrush");
        inspectorTabs.HorizontalContentAlignment=HorizontalAlignment.Stretch;inspectorTabs.VerticalContentAlignment=VerticalAlignment.Stretch;
        var inspectorBackdrop=new Border{Child=inspectorTabs};
        inspectorBackdrop.SetResourceReference(Border.BackgroundProperty,"PanelBrush");
        Grid.SetColumn(inspectorBackdrop,2);inspectorOverlay.Children.Add(inspectorBackdrop);
        inspectScroll=L.With(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new(16,16,16,14),Background=B("PanelBrush")}, "Content", inspector);
        var surfaces=new Grid();
        surfaces.Children.Add(inspectScroll);
        surfaces.Children.Add(BuildLayerInspector());
        var inspectSurface=new Border{Background=B("PanelBrush"),Child=surfaces};
        inspectorTab=L.With(L.With(new TabItem{Background=B("PanelBrush"),HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch}, "Header", L.Get("CguYrQ")), "Content", inspectSurface);
        var curveScroll=L.With(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new(16,16,16,14),Background=B("PanelBrush")}, "Content", curveEditor);
        var curveSurface=new Border{Background=B("PanelBrush"),Child=curveScroll};
        curveEditorTab=L.With(L.With(new TabItem{Background=B("PanelBrush"),HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch}, "Header", L.Get("RCur01")), "Content", curveSurface);
        inspectorTabs.Items.Add(inspectorTab);inspectorTabs.Items.Add(curveEditorTab);
        Grid.SetColumnSpan(floatingPanels,5);Panel.SetZIndex(floatingPanels,20);workspace.Children.Add(floatingPanels);
        layerDockHint.BorderBrush=B("AccentBrush");layerDockHint.Child=Text(L.Get("BP3a1y"),14,"AccentBrush");
        layerDockHint.Width=305;layerDockHint.HorizontalAlignment=HorizontalAlignment.Right;
        Grid.SetColumn(layerDockHint,2);Panel.SetZIndex(layerDockHint,21);workspace.Children.Add(layerDockHint);
        layersPanel.Background=B("PanelBrush");layersPanel.BorderBrush=B("BorderBrush");
        var outer=new Grid();layersPanel.Child=outer;
        outer.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        outer.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var body=new Grid();outer.Children.Add(body);
        BuildLayerPrompts(outer);
        foreach(var height in new[]{new GridLength(64),GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star)})body.RowDefinitions.Add(new(){Height=height});
        var header=new Grid();var drag=LayerDragHandle(L.Get("AiYmlT"));drag.VerticalAlignment=VerticalAlignment.Top;header.Children.Add(drag);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Bottom,Margin=new(6,0,6,5)};
        actions.Children.Add(LayerIcon("⇥",L.Get("BkNi3i"),()=>DockLayers(layerDock=="Floating"?"Inspector":"Floating")));
        var folder=LayerIcon("newFolder",L.Get("D9Pd62"),()=>CreateLayerFolder(focusName:true));actions.Children.Add(folder);layerEditButtons.Add(folder);
        var delete=LayerIcon(AppIcons.Delete,L.Get("CZ2di1"),()=>_=RemoveLayerFolder());actions.Children.Add(delete);layerEditButtons.Add(delete);
        hideLayerGuides.Style=(Style)FindResource("LayerFocusToggleStyle");
        hideLayerGuides.Width=20;hideLayerGuides.Height=21;
        hideLayerGuides.Content=Controls.SheetIcon.For("points");
        hideLayerGuides.ToolTip="Hide all anchors and lines";
        Identify(hideLayerGuides,"Hide all anchors and lines");
        hideLayerGuides.Checked+=(_,_)=>SetLayerGuidesHidden(true);
        hideLayerGuides.Unchecked+=(_,_)=>SetLayerGuidesHidden(false);
        actions.Children.Add(hideLayerGuides);
        recipeButton=LayerIcon("recipe",L.Get("Cj6kFg"),ToggleRecipe);
        actions.Children.Add(recipeButton);
        actions.Children.Add(LayerIcon("×",L.Get("DWutuH"),ToggleLayersPanel));
        layerPromptsToggle=LayerIcon("→",L.Get("ALQmpV"),ToggleLayerPrompts);
        layerPromptsToggle.FontSize=24;layerPromptsToggle.Width=30;layerPromptsToggle.Height=30;
        actions.Children.Add(layerPromptsToggle);
        foreach(FrameworkElement action in actions.Children)action.Margin=new Thickness(0);
        header.Children.Add(actions);body.Children.Add(header);
        var heading=new StackPanel{Margin=new(12,4,12,8)};
        panelTitle.FontSize=12;panelTitle.FontWeight=FontWeights.SemiBold;heading.Children.Add(panelTitle);stateLabel.FontSize=10;stateLabel.TextWrapping=TextWrapping.Wrap;stateLabel.Margin=new(0,3,0,0);heading.Children.Add(stateLabel);
        Grid.SetRow(heading,1);body.Children.Add(heading);
        var navigation=new StackPanel();
        foreach(var (view,label) in new[]{(creationLayersView,"StCrea"),(stackLayersView,"StView")})
        {
            view.Style=(Style)FindResource("LayerOrderViewStyle");
            L.Set(view,"Content",L.Get(label));
            Identify(view,L.Get(label));
            layerOrderViews.Children.Add(view);
        }
        creationLayersView.Click+=(_,_)=>SetLayerOrderView(true);
        stackLayersView.Click+=(_,_)=>SetLayerOrderView(false);
        L.Set(stackLayersView,"ToolTip",L.Get("StHelp"));
        navigation.Children.Add(layerOrderViews);
        filter.FontSize=12;filter.Margin=new(10,0,10,7);L.Set(filter, "ToolTip", L.Get("BmNdOC"));Identify(filter,L.Get("BlniIQ"));navigation.Children.Add(filter);
        Grid.SetRow(navigation,2);body.Children.Add(navigation);
        layerList.Margin=new(3,0,3,5);Identify(layerList,L.Get("Da7NQi"));Grid.SetRow(layerList,3);body.Children.Add(layerList);
        AddLayerResize(outer,HorizontalAlignment.Right,VerticalAlignment.Stretch,Cursors.SizeWE,true,false);
        AddLayerResize(outer,HorizontalAlignment.Stretch,VerticalAlignment.Bottom,Cursors.SizeNS,false,true);
        AddLayerResize(outer,HorizontalAlignment.Right,VerticalAlignment.Bottom,Cursors.SizeNWSE,true,true);
        InitializeLayerRowDrag();
        workspace.SizeChanged+=(_,_)=>{if(!panelDragging)ClampLayerPanel();};
        Loaded+=(_,_)=>{LoadLayerPanelLayout();DockLayers(layerDock);};
    }

    private void SetLayerGuidesHidden(bool hidden)
    {
        imageCanvas.HideLayerGuides=hidden;
        UpdateCanvasRegions();
        if(hidden)imageCanvas.SetLattice(null,null,null);
        else if(document?.Layers.Find(l=>l.Id==selectedLayerId) is {} owner &&
                owner.Reconstructions.Find(p=>p.Id==inspectedPatch) is {} patch &&
                patch.Effects.Find(e=>e.Id==inspectedEffect) is {} effect)
            ConfigureLattice(owner,patch,effect);
        imageCanvas.InvalidateVisual();
    }

    private void AddLayerResize(Grid body,HorizontalAlignment horizontal,VerticalAlignment vertical,Cursor cursor,bool width,bool height)
    {
        var factory=new FrameworkElementFactory(typeof(Border));factory.SetResourceReference(Border.BackgroundProperty,"TransparentBrush");
        var thumb=new Thumb{HorizontalAlignment=horizontal,VerticalAlignment=vertical,Cursor=cursor,Template=new ControlTemplate(typeof(Thumb)){VisualTree=factory}};
        if(width)thumb.Width=height?14:5;if(height)thumb.Height=width?14:5;
        Grid.SetRowSpan(thumb,4);Grid.SetColumnSpan(thumb,Math.Max(1,body.ColumnDefinitions.Count));Panel.SetZIndex(thumb,10);body.Children.Add(thumb);
        thumb.DragDelta+=(_,e)=>{if(layerDock!="Floating")return;ResizeLayerPanel(width?e.HorizontalChange:0,height?e.VerticalChange:0);};
        thumb.DragCompleted+=(_,_)=>SaveLayerPanelLayout();
    }

    internal void ResizeLayerPanel(double width,double height)
    {
        layerFloatWidth=Math.Clamp(layerFloatWidth+width/LayerListWidthScale,CompactLayerListWidth,
            Math.Max(CompactLayerListWidth,(panelWorkspace.ActualWidth-LayerPromptsExtraWidth)/LayerListWidthScale));
        layerFloatHeight=Math.Clamp(layerFloatHeight+height,180,Math.Max(180,panelWorkspace.ActualHeight));ClampLayerPanel();
    }
    internal void MoveLayerPanel(double x,double y){layerFloatX+=x;layerFloatY+=y;ClampLayerPanel();}
    private void ClampLayerPanel()
    {
        if(layerDock!="Floating" || panelWorkspace.ActualWidth<=0)return;
        layersPanel.Width=Math.Min(LayerPanelWidth,Math.Max(MinimumLayerPanelWidth,panelWorkspace.ActualWidth));
        layersPanel.Height=Math.Max(layersPanel.MinHeight,Math.Min(layerFloatHeight,Math.Max(180,panelWorkspace.ActualHeight)));
        Canvas.SetLeft(layersPanel,layerFloatX);Canvas.SetTop(layersPanel,layerFloatY);
    }
    internal void DockLayers(string dock)
    {
        if(layersTab!=null){L.Set(layersTab, "Content", null);inspectorTabs.Items.Remove(layersTab);layersTab=null;}
        floatingPanels.Children.Remove(layersPanel);panelWorkspace.Children.Remove(layersPanel);
        panelWorkspace.ColumnDefinitions[0].Width=new(0);panelWorkspace.ColumnDefinitions[1].Width=new(0);
        panelWorkspace.ColumnDefinitions[0].MinWidth=0;
        layerDock=dock is "Left" or "Inspector"?dock:"Floating";layersPanel.Visibility=Visibility.Visible;
        layersPanel.Width=layersPanel.Height=double.NaN;
        UpdateLayerPromptWidth();
        if(layerDock=="Inspector")
        {
            layersTab=L.With(L.With(new TabItem{}, "Header", LayerDragHandle(L.Get("A570K2"))), "Content", layersPanel);inspectorTabs.Items.Insert(0,layersTab);inspectorTabs.SelectedItem=layersTab;
        }
        else if(layerDock=="Left")
        {
            panelWorkspace.ColumnDefinitions[0].Width=new(LayerPanelWidth);panelWorkspace.ColumnDefinitions[1].Width=new(5);
            panelWorkspace.ColumnDefinitions[0].MinWidth=MinimumLayerPanelWidth;
            Grid.SetColumn(layersPanel,0);Grid.SetColumnSpan(layersPanel,1);panelWorkspace.Children.Add(layersPanel);
        }
        else {floatingPanels.Children.Add(layersPanel);ClampLayerPanel();}
    }
    private void ToggleLayersPanel()
    {
        if(layersPanel.Visibility==Visibility.Visible)
        {
            layersPanel.Visibility=Visibility.Collapsed;
            if(layersTab!=null)layersTab.Visibility=Visibility.Collapsed;
            panelWorkspace.ColumnDefinitions[0].Width=new(0);panelWorkspace.ColumnDefinitions[1].Width=new(0);
            panelWorkspace.ColumnDefinitions[0].MinWidth=0;
            if(layersTab!=null)inspectorTabs.SelectedItem=inspectorTab;
            UpdateLayerPromptWidth();
        }
        else DockLayers(layerDock);
    }
    private void SaveLayerPanelLayout()
    {
        if(App.IsTestRun)return;
        try {Directory.CreateDirectory(Path.GetDirectoryName(PanelLayoutPath)!);File.WriteAllText(PanelLayoutPath,Json.Encode(new LayerPanelLayout{Dock=layerDock,X=layerFloatX,Y=layerFloatY,Width=layerFloatWidth,Height=layerFloatHeight,Version=2,PromptsOpen=layerPromptsOpen}));}
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
    private void LoadLayerPanelLayout()
    {
        if(App.IsTestRun || !File.Exists(PanelLayoutPath))return;
        try
        {
            var layout=Json.Decode<LayerPanelLayout>(File.ReadAllText(PanelLayoutPath));
            if(new[]{layout.X,layout.Y,layout.Width,layout.Height}.Any(v=>!double.IsFinite(v)))return;
            layerDock=layout.Dock;layerFloatX=layout.X;layerFloatY=layout.Y;layerFloatWidth=Math.Clamp(layout.Version<2?layout.Width/2:layout.Width,CompactLayerListWidth,1600);layerFloatHeight=Math.Clamp(layout.Height,180,1600);
            layerPromptsOpen=layout.PromptsOpen && mode!="Output";UpdateLayerPromptWidth();
        }
        catch(Exception error) when(error is IOException or System.Text.Json.JsonException or UnauthorizedAccessException){}
    }
    private sealed class LayerPanelLayout {public int Version{get;set;} public bool PromptsOpen{get;set;} public string Dock{get;set;}="Floating";public double X{get;set;}=16;public double Y{get;set;}=16;public double Width{get;set;}=CompactLayerListWidth;public double Height{get;set;}=540;}
}
