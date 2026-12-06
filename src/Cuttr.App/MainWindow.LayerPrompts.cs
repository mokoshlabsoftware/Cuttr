using System.Windows;
using System.Windows.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    private static readonly (int Value,string Label)[] SamResolutions=
        [(336,"SResDr"),(672,"SResFa"),(1008,"SResSt"),(1344,"SResHi"),(1680,"SResUl")];
    private readonly Border layerPromptsPane=new(){Width=280,Visibility=Visibility.Collapsed,BorderThickness=new(1,0,0,0),Padding=new(12)};
    private readonly StackPanel layerPromptRows=new();
    private readonly TextBlock layerPromptTitle=new(){FontSize=12,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock layerPromptHint=new(){FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,10)};
    private Button? layerPromptHelp;
    private Button? layerPromptsToggle;
    private bool layerPromptsOpen,committingPromptInput;
    private string? layerPromptEditorKey="";
    private Document? layerPromptDocument;
    private GridLength? inspectorWidthBeforePrompts;
    private double inspectorMaxBeforePrompts,inspectorMinBeforePrompts;
    private double LayerPromptsExtraWidth=>layerPromptsOpen?280:0;
    private double LayerListWidthScale=>layerPromptsOpen?1:FoldedLayerListScale;
    private double LayerPanelWidth=>layerFloatWidth*LayerListWidthScale+LayerPromptsExtraWidth;
    private double MinimumLayerPanelWidth=>CompactLayerListWidth*LayerListWidthScale+LayerPromptsExtraWidth;

    private void BuildLayerPrompts(Grid outer)
    {
        layerPromptsPane.BorderBrush=B("BorderBrush");Grid.SetColumn(layerPromptsPane,1);outer.Children.Add(layerPromptsPane);
        var body=new Grid();layerPromptsPane.Child=body;
        body.RowDefinitions.Add(new(){Height=GridLength.Auto});body.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});
        var content=new StackPanel();body.Children.Add(content);
        layerPromptTitle.Foreground=B("PromptBrush");layerPromptHint.Foreground=B("MutedBrush");
        var heading=new DockPanel();
        layerPromptHelp=LayerIcon("?",L.Get("DShGNe"),()=>{});
        layerPromptHelp.FontWeight=FontWeights.Bold;layerPromptHelp.Margin=new(6,0,0,0);
        DockPanel.SetDock(layerPromptHelp,Dock.Right);heading.Children.Add(layerPromptHelp);heading.Children.Add(layerPromptTitle);
        content.Children.Add(heading);content.Children.Add(layerPromptHint);
        var lists=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=layerPromptRows};
        Grid.SetRow(lists,1);body.Children.Add(lists);
    }

    private void ToggleLayerPrompts()
    {
        if(mode=="Output")return;
        layerPromptsOpen=!layerPromptsOpen;UpdateLayerPromptWidth();RefreshLayerPrompts();SaveLayerPanelLayout();
    }

    private void UpdateLayerPromptWidth()
    {
        layerPromptsPane.Visibility=layerPromptsOpen?Visibility.Visible:Visibility.Collapsed;
        layersPanel.MinWidth=MinimumLayerPanelWidth;
        layersPanel.MinHeight=layerPromptsOpen?400:180;
        if(layerPromptsToggle!=null)
        {
            layerPromptsToggle.Visibility=mode=="Output"?Visibility.Collapsed:Visibility.Visible;
            layerPromptsToggle.Content=Controls.SheetIcon.For("right");layerPromptsToggle.RenderTransformOrigin=new(.5,.5);layerPromptsToggle.RenderTransform=new System.Windows.Media.ScaleTransform(layerPromptsOpen?-1:1,1);
            layerPromptsToggle.Background=B(layerPromptsOpen?"HoverBrush":"PanelBrush");
            layerPromptsToggle.Foreground=B(layerPromptsOpen?"PromptBrush":"MutedBrush");
            L.Set(layerPromptsToggle,"AutomationHelp",layerPromptsOpen?L.Get("AeKpSp"):L.Get("Ad3dKJ"));
        }
        if(panelWorkspace==null)return;
        var column=inspectorColumn;
        if(layerDock=="Inspector" && layerPromptsOpen && layersPanel.Visibility==Visibility.Visible)
        {
            if(inspectorWidthBeforePrompts==null){inspectorWidthBeforePrompts=column.Width;inspectorMaxBeforePrompts=column.MaxWidth;inspectorMinBeforePrompts=column.MinWidth;}
            column.MaxWidth=Math.Max(inspectorMaxBeforePrompts,165+280);column.MinWidth=165+280;column.Width=new(Math.Max(165+280,inspectorWidthBeforePrompts.Value.Value));
        }
        else if(inspectorWidthBeforePrompts is {} previous)
        {column.MinWidth=inspectorMinBeforePrompts;column.MaxWidth=inspectorMaxBeforePrompts;column.Width=previous;inspectorWidthBeforePrompts=null;}
        if(layerDock=="Left" && layersPanel.Visibility==Visibility.Visible)
        {panelWorkspace.ColumnDefinitions[0].MinWidth=MinimumLayerPanelWidth;panelWorkspace.ColumnDefinitions[0].Width=new(LayerPanelWidth);}
        ClampLayerPanel();
    }

    private SourceLayer? LayerPromptSource()=>selectedFolderId==null && selectedOutputId==null && mode!="Output"
        && layerList.SelectedItems.Count==1 && layerList.SelectedItem is ListBoxItem{Tag:SourceLayer source}
        && source.Kind!="group" && source.HasPixels && document?.Layers.Contains(source)==true?source:null;

    private List<PromptList> LayerPromptLists(SourceLayer source)
    {
        var ids=document!.Connections.Where(c=>c.LayerId==source.Id).Select(c=>c.PromptListId).ToHashSet();
        return document.PromptLists.Where(p=>ids.Contains(p.Id)).ToList();
    }

    private string? LayerPromptKey()
    {
        if(!layerPromptsOpen || InteractionBlocked || LayerPromptSource() is not {} source)return null;
        return Json.Encode(new{mode,source.Id,source.Name,source.Image,source.Fingerprint,source.Cut,document!.Threshold,document.SamResolution,
            lists=LayerPromptLists(source).Select(p=>new{p.Id,p.Name,p.Text})});
    }

    private void RefreshLayerPrompts()
    {
        if(committingPromptInput)return;
        var source=LayerPromptSource();var key=LayerPromptKey();
        layerPromptsPane.IsEnabled=!InteractionBlocked;
        if(key==layerPromptEditorKey && ReferenceEquals(document,layerPromptDocument))return;
        layerPromptEditorKey=key;layerPromptDocument=document;
        layerPromptRows.Children.Clear();
        L.Set(layerPromptTitle, "Text", source==null?L.Get("AdFnGX"):L.Concat(source.Name,L.Get("EjhclR")));
        layerPromptHint.Visibility=source==null?Visibility.Visible:Visibility.Collapsed;
        L.Set(layerPromptHint, "Text", source==null?L.Get("A4txws"):"");
        if(layerPromptHelp!=null)layerPromptHelp.Visibility=source==null?Visibility.Collapsed:Visibility.Visible;
        if(key==null || source==null)return;
        layerPromptRows.Children.Add(BuildPromptListsEditor(source,showPromptButtons:true));
    }

    private Expander BuildPromptListsEditor(SourceLayer source,bool showPromptButtons=false)
    {
        var prompts=new StackPanel();
        var inputs=new List<TextBox>();
        var commits=new List<Action>();
        var createRegions=Button(L.Get("A2i7Px"),()=>
        {
            foreach(var commit in commits)commit();
            _=CreateLayerRegions();
        });
        createRegions.Style=(Style)FindResource("RegionCreateSplitButtonStyle");
        var resolution=BuildSamResolutionButton();
        var createSplit=new Grid{Margin=new(0,0,6,0)};
        createSplit.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});createSplit.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        createSplit.Children.Add(createRegions);Grid.SetColumn(resolution,1);createSplit.Children.Add(resolution);
        void UpdateCreateRegions()=>createRegions.IsEnabled=!busy && inputs.Any(input=>!string.IsNullOrWhiteSpace(input.Text));
        calculationButtons.Add(new(createRegions));
        createRegions.Tag=(Func<bool>)(()=>inputs.Any(input=>!string.IsNullOrWhiteSpace(input.Text)));
        calculationButtons.Add(new(resolution));resolution.Tag=(Func<bool>)(()=>document!=null);
        foreach(var node in LayerPromptLists(source))
        {
            var heading=new DockPanel();
            var menu=new ContextMenu();
            var options=LayerIcon("⋯",L.Get("D744di"),()=>{});
            options.ContextMenu=menu;
            options.Click+=(_,_)=>{menu.PlacementTarget=options;menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;menu.IsOpen=true;};
            DockPanel.SetDock(options,Dock.Right);heading.Children.Add(options);
            var name=Text(node.Name,12,"PromptBrush");name.VerticalAlignment=VerticalAlignment.Center;name.TextWrapping=TextWrapping.Wrap;
            heading.Children.Add(name);prompts.Children.Add(heading);
            var input=new TextBox{Text=node.Text,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,
                MinHeight=60,MaxHeight=130,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,IsReadOnly=mode=="Output",Tag=node.Id};
            Identify(input,L.Get("D744di"));
            var promptButtons=new StackPanel();
            if(showPromptButtons)
            {
                foreach(var prompt in node.Prompts)
                {
                    var row=new Grid{Margin=new(0,0,6,4)};
                    var matchingRegions=LayerRegions(source).Where(region=>region.Prompt.Equals(prompt,StringComparison.OrdinalIgnoreCase)).ToList();
                    var empty=matchingRegions.Count>0 && matchingRegions.All(EmptyPromptRegion);
                    var preview=Button(prompt,()=>_ = PreviewLayerPrompt(prompt),L.Concat(L.Get("AbKcAZ"),prompt,empty?L.Get("REmpty"):""));
                    preview.Foreground=B(empty?"EmptyPromptBrush":"PromptBrush");
                    preview.Content=Controls.InverseSurface.UseInk(new TextBlock { Text=prompt, TextWrapping=TextWrapping.Wrap });
                    preview.Style=(Style)FindResource("LayerPromptButtonStyle");
                    preview.Padding=new(10,6,36,6);preview.Margin=new(0);
                    preview.Uid="LayerPrompt";preview.Tag=(Func<bool>)(()=>true);preview.IsEnabled=!busy;
                    calculationButtons.Add(new(preview));
                    row.Children.Add(preview);
                    var remove=LayerIcon("×",L.Concat(L.Get("DuljVM"),prompt),()=>RemoveLayerPrompt(source,node,prompt));
                    remove.HorizontalAlignment=HorizontalAlignment.Right;remove.VerticalAlignment=VerticalAlignment.Center;
                    remove.Margin=new(0,0,8,0);remove.Uid="RemoveLayerPrompt";
                    remove.Tag=(Func<bool>)(()=>mode!="Output");remove.IsEnabled=!busy && mode!="Output";
                    calculationButtons.Add(new(remove));row.Children.Add(remove);
                    promptButtons.Children.Add(row);
                }
                prompts.Children.Add(promptButtons);
            }
            prompts.Children.Add(input);
            var originalText=node.Text;
            void CommitInput()
            {
                if(InteractionBlocked || mode=="Output" || input.Text==originalText || document?.PromptLists.Contains(node)!=true)return;
                originalText=input.Text;node.Text=input.Text;source.Cut=true;
                committingPromptInput=true;
                try{graph.Bind(document);MarkEdited(true);UpdateCanvasRegions();}
                finally{committingPromptInput=false;}
                // Keep the clicked control alive until its click/menu action has finished.
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>{RefreshList();RefreshInspector();}));
            }
            input.LostKeyboardFocus+=(_,_)=>CommitInput();
            inputs.Add(input);commits.Add(CommitInput);
            input.TextChanged+=(_,_)=>UpdateCreateRegions();
            if(showPromptButtons)
            {
                var editing=node.Prompts.Length==0;
                var edit=LayerIcon("✎",L.Get("LPtEdt"),()=>{});
                DockPanel.SetDock(edit,Dock.Right);heading.Children.Insert(1,edit);
                void UpdateView()
                {
                    input.Visibility=editing?Visibility.Visible:Visibility.Collapsed;
                    promptButtons.Visibility=editing?Visibility.Collapsed:Visibility.Visible;
                    edit.Content=Controls.SheetIcon.For(editing?"check":"outline");
                    L.Set(edit,"ToolTip",L.Get(editing?"LPtViw":"LPtEdt"));
                    Identify(edit,L.Get(editing?"LPtViw":"LPtEdt"));
                }
                edit.Click+=(_,_)=>
                {
                    editing=!editing;
                    if(!editing)CommitInput();
                    UpdateView();
                    if(editing){input.Focus();input.CaretIndex=input.Text.Length;}
                };
                UpdateView();
            }
            prompts.Children.Add(BuildPromptListFileActions(node,CommitInput,input));
            AddMenu(menu,L.Get("Dfsz9b"),()=>{CommitInput();OpenPromptCollections(node.Id);},true);
            menu.Opened+=(_,_)=>
            {
                CommitInput();
                foreach(var item in menu.Items.OfType<MenuItem>())item.IsEnabled=!busy && mode!="Output" && node.Prompts.Length>0;
            };
        }
        if(!LayerPromptLists(source).Any() && mode!="Output")prompts.Children.Add(Button(L.Get("EB6zWE"),CreateLayerPromptNode));
        UpdateCreateRegions();
        if(mode!="Output")prompts.Children.Add(createSplit);
        return L.With(new Expander{IsExpanded=true,Content=prompts,Foreground=B("TextBrush"),Margin=new(0,8,0,8),IsEnabled=!InteractionBlocked},"Header",L.Get("D744di"));
    }

    private void RemoveLayerPrompt(SourceLayer source,PromptList node,string prompt)
    {
        if(busy || mode=="Output" || document?.Layers.Contains(source)!=true || !document.PromptLists.Contains(node))return;
        var text=string.Join("\n",node.Text.Split('\n').Where(line=>
            !string.Join(" ",line.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).Equals(prompt,StringComparison.OrdinalIgnoreCase)));
        if(text==node.Text)return;
        node.Text=text;source.Cut=true;CommitLayerPrompts();
    }

    private Button BuildSamResolutionButton()
    {
        var resolution=Button(SamResolutionText(),()=>{} ,L.Get("SResTp"));
        resolution.Style=(Style)FindResource("RegionResolutionSplitButtonStyle");
        Identify(resolution,L.Get("SResNm"));
        var resolutionMenu=new ContextMenu();resolution.ContextMenu=resolutionMenu;
        foreach(var option in SamResolutions)
        {
            var value=option.Value;
            var item=L.With(new MenuItem{IsCheckable=true,IsChecked=(document?.SamResolution??1008)==value},
                "Header",L.Format("SResIt",value,L.Get(option.Label)));
            item.Click+=(_,_)=>SetSamResolution(value);
            resolutionMenu.Items.Add(item);
        }
        resolution.Click+=(_,_)=>{resolutionMenu.PlacementTarget=resolution;resolutionMenu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;resolutionMenu.IsOpen=true;};
        return resolution;
    }

    private string SamResolutionText()
    {
        int value=document?.SamResolution??1008;
        string label=SamResolutions.FirstOrDefault(item=>item.Value==value).Label??"SResSt";
        return L.Format("SResBt",value,L.Get(label));
    }

    private void SetSamResolution(int value)
    {
        if(busy || document==null || !SamResolutions.Any(item=>item.Value==value) || document.SamResolution==value)return;
        document.SamResolution=value;MarkEdited(true);RefreshLayerPrompts();RefreshList();RefreshInspector();
        L.Set(status,"Text",L.Format("SResCh",value,L.Get(SamResolutions.Single(item=>item.Value==value).Label)));
    }

    private void CommitLayerPrompts()
    {
        graph.Bind(document!);MarkEdited(true);RefreshList();RefreshInspector();UpdateCanvasRegions();
    }

    private void CreateLayerPromptNode()
    {
        if(InteractionBlocked || document==null || LayerPromptSource() is not {} source || LayerPromptLists(source).Count>0)return;
        AttachLayerPromptNode(source);CommitLayerPrompts();
    }

    private PromptList AttachLayerPromptNode(SourceLayer source)
    {
        var node=new PromptList{Name=source.Name+" prompts",X=source.X-340,Y=source.Y};
        document!.PromptLists.Add(node);document.Connections.Add(new(){LayerId=source.Id,PromptListId=node.Id});
        source.Cut=true;
        return node;
    }

    private Task PreviewLayerPrompt(string prompt)
    {
        if(busy)return Task.CompletedTask;
        inspectParts=false;
        regionToggle.IsChecked=true;regionPoints.IsChecked=true;UpdateCanvasRegions();
        var matches=imageCanvas.DisplayedRegions.Where(r=>!r.Region.IsAlpha && r.Region.Prompt.Equals(prompt,StringComparison.OrdinalIgnoreCase)).ToList();
        if(matches.Count>0)
        {
            var index=matches.FindIndex(r=>r.Region.Id==imageCanvas.ActiveRegionId);
            imageCanvas.SelectRegion(matches[(index+1)%matches.Count].Region.Id);return Task.CompletedTask;
        }
        return CreateLayerRegions(prompt);
    }
}
