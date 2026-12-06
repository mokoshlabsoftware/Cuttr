using System.Windows;
using System.Windows.Controls;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    private ScrollViewer inspectScroll = null!;
    private readonly DockPanel layerInspector = new() { Visibility=Visibility.Collapsed };
    private readonly StackPanel layerHeader = new() { Margin=new(12,10,12,8) };
    private readonly TabControl layerPages = new();
    private readonly TabItem familyPage = new(), curvesPage = new(), fillerPage = new(), commonPage = new(), debugPage = new();
    private RadioButton? inspectorOutlineButton, inspectorFillerButton;

    private DockPanel BuildLayerInspector()
    {
        DockPanel.SetDock(layerHeader,Dock.Top);
        layerInspector.Children.Add(layerHeader);
        layerPages.Style=(Style)FindResource("LayerInspectorTabs");
        var header=(DataTemplate)FindResource("LayerFolderHeader");
        foreach (var (page,key,icon) in new[] { (familyPage,"A4Q9bh","familyFolder"), (curvesPage,"AdOutl","curvesFolder"),
                                                (fillerPage,"AdFill","fillerFolder"), (commonPage,"AcArea","commonFolder"),
                                                (debugPage,"AM0tEe","debugFolder") })
        {
            var label=L.Get(key);
            L.Set(page,"Header",label);
            Identify(page,label);
            L.Set(page,"ToolTip",label);
            page.Tag=icon;
            page.HeaderTemplate=header;
            page.Padding=new(0);
            page.Content=new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled, Padding=new(12,8,12,12) };
            layerPages.Items.Add(page);
        }
        layerPages.SelectionChanged+=(_,e)=>{if(e.OriginalSource==layerPages)RefreshAnchorInspector();};
        commonPage.IsEnabled=false;
        ToolTipService.SetShowOnDisabled(commonPage,true);
        L.Set(commonPage,"ToolTip",L.Get("AcHint"));
        layerInspector.Children.Add(layerPages);
        return layerInspector;
    }

    private void ShowLayerRelationships(SourceLayer selected)
    {
        inspectScroll.Visibility=Visibility.Collapsed;
        layerInspector.Visibility=Visibility.Visible;
        bool editable=mode=="Source" && !selected.IsInitialImage;
        if(layerHeader.Children.Count==0)
        {
            var caption=Text(L.Get("A1qxwu"),10,"MutedBrush");
            caption.FontWeight=FontWeights.Light;
            caption.FontFamily=new System.Windows.Media.FontFamily("Segoe UI");
            caption.Margin=new(0,0,0,3);
            layerHeader.Children.Add(caption);
            layerHeader.Children.Add(editable ? LayerNameEditor(selected) : Text(selected.Name,14));
        }

        var shape=editable ? selected.LayerOutline : null;
        if(shape!=null)
        {
            AddSelectionModes(layerHeader,selected,shape);
            AddInspectorEditTargets(selected);
        }
        var family=new StackPanel();
        BuildLayerFamily(family,selected);
        ((ScrollViewer)familyPage.Content).Content=family;
        bool supportsFiller=shape!=null && selected.CastShadow==null;
        bool supportsRefit=supportsFiller && selected.VectorOwnership!=null;
        fillerPage.IsEnabled=supportsFiller || shape!=null && selected.FillerOutline!=null;
        curvesPage.IsEnabled=shape!=null;
        debugPage.IsEnabled=shape!=null;
        if(shape!=null)
        {
            var curves=new StackPanel();
            if(supportsRefit)AddCurveSensitivityControls(curves,selected);
            AddPushPullControl(curves,selected,shape);
            ((ScrollViewer)curvesPage.Content).Content=curves;
        }
        if(fillerPage.IsEnabled)
        {
            var filler=new StackPanel();
            if(selected.FillerOutline is {} fill)
            {
                AddPushPullControl(filler,selected,fill);
                AddFillBlurControl(filler,selected,fill);
            }
            if(supportsFiller)AddProceduralFillerInspector(filler,selected);
            ((ScrollViewer)fillerPage.Content).Content=filler;
        }
        if(shape!=null)((ScrollViewer)debugPage.Content).Content=BuildAnchorReport(shape);
        RefreshCommonArea();
        if(layerPages.SelectedContent is not ScrollViewer { Content:not null })layerPages.SelectedItem=familyPage;
    }

    private void AddFillBlurControl(Panel panel,SourceLayer layer,BezierRegion fill)
    {
        var groups=fill.Contours.GroupBy(c=>c.FillGroup).OrderBy(g=>g.Key).ToList();
        if(groups.Count==0)return;
        var heading=new DockPanel { Margin=new(0,8,0,0) };
        var help=HelpIcon(L.Get("FaBHlp"));
        DockPanel.SetDock(help,Dock.Right);heading.Children.Add(help);
        heading.Children.Add(Text(L.Get("FaBlur"),13));panel.Children.Add(heading);
        var choice=new ComboBox();
        foreach(var group in groups)choice.Items.Add(L.Format("FaBGrp",group.Key+1));
        Identify(choice,L.Get("AdFill"));panel.Children.Add(choice);
        var slider=new Slider { Minimum=0,Maximum=128,TickFrequency=1,IsSnapToTickEnabled=true };
        Identify(slider,L.Get("FaBlur"));panel.Children.Add(slider);
        var line=new DockPanel();
        var value=Text("",13);DockPanel.SetDock(value,Dock.Right);line.Children.Add(value);
        var apply=Button(L.Get("PpAppl"),async ()=>
        {
            if(busy || document?.Layers.Contains(layer)!=true || choice.SelectedIndex<0)return;
            var group=groups[choice.SelectedIndex];
            foreach(var c in group)c.AlphaBoxBlur=(int)slider.Value;
            MarkEdited(false);
            await UpdateCurveCut(layer);
        });
        line.Children.Add(apply);panel.Children.Add(line);
        void Refresh()
        {
            value.Text=$"{(int)slider.Value} px";
            apply.IsEnabled=!busy && choice.SelectedIndex>=0 && groups[choice.SelectedIndex].First().AlphaBoxBlur!=(int)slider.Value;
        }
        slider.ValueChanged+=(_,_)=>Refresh();
        choice.SelectionChanged+=(_,_)=>{
            if(choice.SelectedIndex>=0)slider.Value=groups[choice.SelectedIndex].First().AlphaBoxBlur;
            Refresh();
        };
        var selected=groups.FindIndex(g=>g.Any(c=>c.Vertices.Any(v=>imageCanvas.SelectedVertices.Contains(v))));
        choice.SelectedIndex=Math.Max(0,selected);
    }

    private void AddPushPullControl(Panel panel, SourceLayer layer, BezierRegion shape)
    {
        var controls=new StackPanel { Margin=new(0,10,0,4) };
        var heading=new DockPanel();
        string Display(int pixels)=>pixels.ToString("+0;-0;0")+" px";
        var value=Text(Display(shape.PushPull),13);
        DockPanel.SetDock(value,Dock.Right);
        heading.Children.Add(value);
        var help=HelpIcon(L.Get("PpHelp"));
        DockPanel.SetDock(help,Dock.Right);
        heading.Children.Add(help);
        heading.Children.Add(Text(L.Get("PpName"),13));
        controls.Children.Add(heading);
        var slider=new Slider { Minimum=-64, Maximum=64, Value=shape.PushPull, TickFrequency=1, IsSnapToTickEnabled=true };
        Identify(slider,L.Get("PpName"));
        controls.Children.Add(slider);
        var apply=Button(L.Get("PpAppl"),async ()=>
        {
            if(busy || document?.Layers.Contains(layer)!=true || shape.PushPull==(int)slider.Value)return;
            layer.VectorSource ??= new LayerBacking { Image=layer.Image, Left=layer.Left, Top=layer.Top,
                Width=layer.Width, Height=layer.Height };
            shape.PushPull=(int)slider.Value;
            MarkEdited(false);
            imageCanvas.InvalidateVisual();
            await UpdateCurveCut(layer);
        });
        bool Changed() => shape.PushPull!=(int)slider.Value;
        apply.Tag=(Func<bool>)Changed;
        calculationButtons.Add(new(apply));
        apply.IsEnabled=false;
        slider.ValueChanged+=(_,_)=>{value.Text=Display((int)slider.Value);apply.IsEnabled=!busy && Changed();};
        controls.Children.Add(apply);
        panel.Children.Add(controls);
    }

    private void AddInspectorEditTargets(SourceLayer layer)
    {
        var bar=new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Center,
            Margin=new(0,2,0,0) };
        RadioButton Target(string icon,string key,Action edit)
        {
            var button=new RadioButton { Style=(Style)FindResource("LayerFocusToggleStyle"), Width=38, Height=30,
                Content=SheetIcon.For(icon,20) };
            Identify(button,L.Get(key));
            L.Set(button,"ToolTip",L.Get(key));
            button.Click+=(_,_)=>edit();
            bar.Children.Add(button);
            return button;
        }
        inspectorOutlineButton=Target("outline","BlyEdt",()=>EditLayerOutline(layer));
        inspectorFillerButton=Target("filler","BlyFil",()=>_=EditFillerOutline(layer));
        layerHeader.Children.Add(bar);
        RefreshInspectorEditTarget();
    }

    private void RefreshInspectorEditTarget()
    {
        if(inspectorOutlineButton==null || inspectorFillerButton==null)return;
        var owner=document?.Layers.Find(l=>l.Id==selectedLayerId);
        var active=imageCanvas.ActiveRegionId;
        inspectorOutlineButton.IsChecked=active!=null && owner?.LayerOutline?.Id==active;
        inspectorFillerButton.IsChecked=active!=null && owner?.FillerOutline?.Id==active;
    }

    private void BuildLayerFamily(Panel panel,SourceLayer selected)
    {
        var layers=document!.Layers;
        if(mode=="Source" && selected.IsInitialImage && selected.Kind!="group")
            panel.Children.Add(Button(L.Get("SrcRld"),()=>_=ChooseSourceReplacement(selected),L.Get("SrcTip")));
        void Relatives(string key,IEnumerable<SourceLayer> relatives)
        {
            var title=Text(L.Get(key),11,"MutedBrush");
            title.Margin=new(0,6,0,4);
            panel.Children.Add(title);
            var items=relatives.ToList();
            if(items.Count==0)panel.Children.Add(Text(L.Get("CMRMOh"),12,"MutedBrush"));
            foreach(var relative in items)
            {
                var art=Thumbnail(string.IsNullOrEmpty(relative.Thumbnail)?relative.Image:relative.Thumbnail);
                art.Width=art.Height=42;
                var card=new DockPanel();
                card.Children.Add(art);
                card.Children.Add(new TextBlock { Text=relative.Name, TextTrimming=TextTrimming.CharacterEllipsis,
                    VerticalAlignment=VerticalAlignment.Center });
                var link=Button(relative.Name,()=>
                {
                    if(OutputWorkspace)SetMode("Source");
                    SelectLayerRow(relative);
                    foreach(var folder in FolderLineage(relative.FolderId))collapsedGroups.Remove(folder.Id);
                    if(!relative.Name.Contains(filter.Text,StringComparison.OrdinalIgnoreCase))filter.Clear();
                    RefreshList();RefreshInspector();UpdatePreview();
                    if(cachedLayerRows.TryGetValue(relative,out var row))layerList.ScrollIntoView(row.Row);
                });
                link.Content=InverseSurface.UseInk(card);
                link.Padding=new(4,2,6,2);
                link.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                panel.Children.Add(link);
            }
        }
        if(selected.ReconstructionSource is {} source && layers.Find(l=>l.Id==source.LayerId) is {} owner &&
           owner.Reconstructions.Find(p=>p.Id==source.AttachmentId) is {} patch &&
           patch.Effects.Find(e=>e.Id==source.EffectId) is {} effect)
        {
            panel.Children.Add(Text(L.Get("ET35u1"),11,"MutedBrush"));
            panel.Children.Add(Button($"{owner.Name} / {EffectTitle(effect.Kind)}",()=>
            {
                if(OutputWorkspace)SetMode("Source");
                InspectReconstruction(patch,effect);
            }));
        }
        else Relatives("ET35u1",layers.Where(l=>l.Id==selected.VectorParentId));
        if(selected.MergeInputs is {} inputs)
            Relatives("DPTIbC",layers.Where(l=>inputs.ContainsKey(l.Id)));
        Relatives("CxVWRt",layers.Where(l=>l.VectorParentId==selected.Id || l.ReconstructionSource?.LayerId==selected.Id ||
            l.MergeInputs?.ContainsKey(selected.Id)==true));
    }
}
