using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow : UserControl
{
    private readonly WorkerClient worker = new();
    private Document? document;
    private string? projectPath;
    private bool dirty, busy, rebuilding, closingApproved;
    private string mode = "Source";
    private string? selectedLayerId, selectedOutputId;
    private bool showMask;
    private static string BedGamesExample => Path.Combine(App.Root,"example","bed games.cuttr");
    private readonly ImageCanvas imageCanvas = new();
    private readonly NodeCanvas graph = new();
    private readonly Grid center = new();
    private readonly StackPanel welcome = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 520 };
    private readonly ListBox layerList = new();
    private readonly StackPanel inspector = new();
    private readonly FileProgressScreen fileProgress = new();
    private readonly TextBlock status = new(), elapsed = new(), documentLabel = new(), panelTitle = new(), viewTitle = new(), zoomLabel = new(), stateLabel = new();
    private readonly ProgressBar progress = new() { Height = 3, Minimum = 0, Maximum = 1 };
    private readonly TextBlock progressCount = new() { VerticalAlignment=VerticalAlignment.Center, Margin=new(12,0,0,0), Visibility=Visibility.Collapsed };
    private readonly CheckBox isolate = L.With(new global::System.Windows.Controls.CheckBox(){ Margin = new(10,0,12,0),VerticalAlignment = VerticalAlignment.Center }, "Content", L.Get("Bo6iqx"));
    private readonly ToggleButton focusOnIsolate = L.With(L.With(new ToggleButton { IsChecked=true }, "Content", Controls.SheetIcon.For("target")), "ToolTip", L.Get("FIsTip"));
    private readonly Button exportButton, cancelButton, toolbarCancelButton, saveButton;
    private readonly Button undoButton, redoButton;
    private readonly WrapPanel nodeActions = new() { Orientation = Orientation.Horizontal };
    private readonly Dictionary<string, Button> modeButtons = [];
    private readonly List<Button> lockedButtons = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly Stopwatch watch = new();
    private double? estimatedProgress;
    private CancellationTokenSource? cancellation;
    private readonly Stack<HistorySnapshot> undo = new(), redo = new();
    private readonly HashSet<string> collapsedGroups = [];
    private HistorySnapshot snapshot = HistorySnapshot.Empty;
    private readonly TextBox filter = L.With(new global::System.Windows.Controls.TextBox(){ Margin = new(12,0,12,8),Height = 33 }, "ToolTip", L.Get("ARhxLH"));

    private Brush B(string key) => (Brush)FindResource(key);
    private static void Identify(DependencyObject item, string name) { L.Set(item, "AutomationName", name); AutomationProperties.SetAutomationId(item,L.InvariantText(name).Replace(" ","")); }
    private TextBlock Text(string value, double size=13, string color="TextBrush") => L.With(new global::System.Windows.Controls.TextBlock(){ FontSize=size,Foreground=B(color),TextWrapping=TextWrapping.Wrap }, "Text", value);
    private Button Button(string label, Action action, string? tip=null)
    {
        var button=L.With(L.With(new Button { }, "Content", label), "ToolTip", tip??label);
        if(label is "+" or "−" or "×")button.Content=Controls.SheetIcon.For(label=="+"?"plus":label=="−"?"minus":"close");
        Identify(button,tip??label); button.Click+=(_,_)=>action(); return button;
    }
    private Button AsyncButton(string label, Func<Task> action, string? tip=null)
    {
        var button=Button(label,async ()=>await action(),tip); lockedButtons.Add(button); return button;
    }
    private Button ToolbarIcon(string icon,string label,Action action,string? tip=null)
    {
        var button=new Button{Content=SheetIcon.For(icon,20),Width=38,Padding=new(0)};
        Identify(button,label);L.Set(button,"ToolTip",tip??label);
        ToolTipService.SetShowOnDisabled(button,true);
        button.Click+=(_,_)=>action();
        return button;
    }
    private readonly bool legacyLayerTest;

    internal EditorWindow Shell { get; }
    internal void ShowBusyCloseStatus() => L.Set(status,"Text",L.Get("BBOL6X"));
    internal event EventHandler? Closed;
    internal void Close() => Shell.Close();
    internal string Title => Shell.Title;
    internal bool IsBusy => busy;
    internal bool NeedsConfirmation => dirty && !closingApproved;
    internal bool HasDocument => document != null;
    internal string? OpenedPath { get; private set; }
    internal string? DocumentPath => projectPath ?? OpenedPath;
    internal string TabName => (DocumentPath is {} path ? Path.GetFileName(path) :
        document?.Name ?? L.Get("TabNew")) + (dirty ? " *" : "");
    internal string Caption { get; private set; } = WorkingVersion.Identity;

    internal MainWindow(EditorWindow shell, bool legacyLayerTest)
    {
        Shell=shell;
        this.legacyLayerTest=legacyLayerTest;
        Background=B("WindowBrush");Foreground=B("TextBrush");SetResourceReference(FontFamilyProperty,SystemFonts.MessageFontFamilyKey);FontSize=13;
        AllowDrop=true;
        var root=new Grid { Background=B("WindowBrush") }; L.Set(this, "Content", root);
        root.RowDefinitions.Add(new(){Height=new GridLength(108)});
        root.RowDefinitions.Add(new(){Height=new GridLength(48)});
        root.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        root.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var header=new Grid();
        header.RowDefinitions.Add(new(){Height=new GridLength(32)});
        header.RowDefinitions.Add(new(){Height=new GridLength(32)});
        header.RowDefinitions.Add(new(){Height=new GridLength(44)});
        root.Children.Add(header);
        var toolbar=new DockPanel { Margin=new(10,0,6,0), LastChildFill=true };
        var rightActions=new StackPanel{Orientation=Orientation.Horizontal};
        DockPanel.SetDock(rightActions,Dock.Right);toolbar.Children.Add(rightActions);
        exportButton=AsyncButton(L.Get("DCm3MR"),ExportDialog,L.Get("DBCuQ0"));
        rightActions.Children.Add(exportButton);
        toolbarCancelButton=Button(L.Get("DooRIY"),CancelOperation);
        toolbarCancelButton.Visibility=Visibility.Collapsed;
        rightActions.Children.Add(toolbarCancelButton);
        var fileActions=new StackPanel { Orientation=Orientation.Horizontal };
        fileActions.Children.Add(AsyncButton(L.Get("BkpS8j"),OpenPsd,L.Get("Bxf1ks")));
        fileActions.Children.Add(AsyncButton(L.Get("C14hRY"),OpenProject));
        saveButton=AsyncButton(L.Get("DxuDEA"),()=>SaveProject(false),L.Get("DAP23m"));fileActions.Children.Add(saveButton);
        foreach (Button action in fileActions.Children) action.Background = B("PanelBrush");
        foreach (Button action in rightActions.Children) action.Background = B("PanelBrush");
        toolbar.Children.Add(fileActions);
        header.Children.Add(BuildTitleBar());
        var toolbarBorder=new Border{Background=B("PanelBrush"),BorderBrush=B("BorderBrush"),BorderThickness=new(0,1,0,1),Child=toolbar};
        Grid.SetRow(toolbarBorder,2);header.Children.Add(toolbarBorder);
        var tabs=new DockPanel { Background=B("PanelBrush"),LastChildFill=true };
        var tabStack=new StackPanel { Orientation=Orientation.Horizontal,Margin=new(10,0,0,0) };
        foreach(var name in new[]{"Source","Nodes","Output","Art"})
        {
            string icon=name switch {"Source"=>"workingLayers","Output"=>"outputLayers","Art"=>"paint",_=>"points"};
            var button=ToolbarIcon(icon,L.Mode(name),()=>SetMode(name));
            button.Width=double.NaN;button.MinWidth=58;button.Padding=new(6,1,6,1);
            var contents=new StackPanel();
            contents.Children.Add(SheetIcon.For(icon,18));
            var caption=InverseSurface.UseInk(new TextBlock{FontSize=10,HorizontalAlignment=HorizontalAlignment.Center});
            contents.Children.Add(caption);button.Content=contents;modeCaptions[name]=caption;
            modeButtons[name]=button;tabStack.Children.Add(button);
        }
        tabStack.Children.Add(new Border{Width=1,Height=24,Margin=new(4,0,12,0),VerticalAlignment=VerticalAlignment.Center,Background=B("BorderBrush")});
        tabStack.Children.Add(ToolbarIcon("layerPanel",L.Get("Da7NQi"),ToggleLayersPanel,L.Get("B3GNSw")));
        regionAcquisitionButton=BuildRegionAcquisitionSettings();tabStack.Children.Add(regionAcquisitionButton);
        samPreviewButton=ToolbarIcon("samPreview",L.Get("TbSamP"),async ()=>
        {
            if(document==null)return;
            try{await FlushReconstruction();}catch(Exception ex){ShowError(ex.Message);return;}
            if(samWindow?.IsVisible==true){samWindow.Activate();return;}
            samWindow=new SamPreviewWindow(document,selectedLayerId,worker){Owner=Shell};
            samWindow.Show();
        });tabStack.Children.Add(samPreviewButton);
        exportSettingsButton=BuildExportSettings();tabStack.Children.Add(exportSettingsButton);
        bezierCurveSettingsButton=BuildBezierCurveSettings();tabStack.Children.Add(bezierCurveSettingsButton);
        focusOnIsolate.Style=(Style)FindResource("LayerFocusToggleStyle");Identify(focusOnIsolate,L.Get("FIsTog"));L.Set(focusOnIsolate,"AutomationHelp",L.Get("FIsTip"));tabStack.Children.Add(focusOnIsolate);
        InstallPaintWorkspace(tabStack);
        undoButton=ToolbarIcon("undo",L.Get("CfOr8U"),Undo,L.Get("TbUndo"));
        redoButton=ToolbarIcon("redo",L.Get("AVlIyu"),Redo,L.Get("TbRedo"));
        AutomationProperties.SetAcceleratorKey(undoButton,"Ctrl+Z");
        AutomationProperties.SetAcceleratorKey(redoButton,"Ctrl+Y");
        tabStack.Children.Add(undoButton);tabStack.Children.Add(redoButton);
        var regionTools=new StackPanel{Orientation=Orientation.Horizontal};
        BuildRegionTools(regionTools);tabStack.Children.Add(regionTools);
        tabs.Children.Add(tabStack);
        var viewTools=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,0,12,0) }; DockPanel.SetDock(viewTools,Dock.Right);
        viewTools.Children.Add(ToolbarIcon("minus",L.Get("DWzKzw"),()=>Zoom(.8)));
        zoomLabel.Width=50;zoomLabel.TextAlignment=TextAlignment.Center;zoomLabel.VerticalAlignment=VerticalAlignment.Center;viewTools.Children.Add(zoomLabel);
        viewTools.Children.Add(ToolbarIcon("plus",L.Get("D0G5Fa"),()=>Zoom(1.25)));
        viewTools.Children.Add(ToolbarIcon("fitView",L.Get("AtzuTF"),FitView,L.Get("D1AVq4")));
        viewTools.Children.Add(ToolbarIcon("actualSize",L.Get("DwavtY"),ActualSize));
        foreach (var action in tabStack.Children.OfType<Button>()) action.Background = B("PanelBrush");
        foreach (var action in viewTools.Children.OfType<Button>()) action.Background = B("PanelBrush");
        tabs.Children.Add(viewTools);
        var upperTabs=new Grid();upperTabs.Children.Add(tabs);
        Grid.SetRow(upperTabs,1);root.Children.Add(upperTabs);
        var workspace=new Grid();workspace.ColumnDefinitions.Add(new(){Width=new GridLength(0)});workspace.ColumnDefinitions.Add(new(){Width=new GridLength(0)});workspace.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});workspace.ColumnDefinitions.Add(new(){Width=new GridLength(0)});workspace.ColumnDefinitions.Add(new(){Width=new GridLength(0)});Grid.SetRow(workspace,2);root.Children.Add(workspace);
        center.RowDefinitions.Add(new(){Height=GridLength.Auto});center.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});Grid.SetColumn(center,2);workspace.Children.Add(center);
        nodeActions.Margin=new(14,10,8,6);
        var add=Button(L.Get("BU3Wq3"),()=>graph.AddPrompt());nodeActions.Children.Add(add);
        var collections=Button(L.Get("Baf3pH"),()=>OpenPromptCollections(),L.Get("ESTR61"));nodeActions.Children.Add(collections);lockedButtons.Add(collections);
        if(legacyLayerTest)
        {
            var example=Button(L.Get("EfAONY"),ApplyExamplePrompts);nodeActions.Children.Add(example);lockedButtons.Add(example);
        }
        nodeActions.Children.Add(Button(L.Get("B11gPs"),()=>graph.Arrange()));
        nodeActions.Children.Add(Button(L.Get("CfOr8U"),Undo));nodeActions.Children.Add(Button(L.Get("AVlIyu"),Redo));center.Children.Add(nodeActions);
        var stage=new Grid();Grid.SetRow(stage,1);center.Children.Add(stage);stage.Children.Add(imageCanvas);stage.Children.Add(graph);stage.Children.Add(welcome);
        var intro=Text(L.Get("EYHktT"),16,"MutedBrush");intro.Margin=new(0,16,0,24);welcome.Children.Add(intro);
        var welcomeActions=new StackPanel{Orientation=Orientation.Horizontal};welcomeActions.Children.Add(AsyncButton(L.Get("Eiio6Y"),OpenPsd));welcomeActions.Children.Add(AsyncButton(L.Get("BBsko0"),()=>Shell.OpenFiles([BedGamesExample])));welcome.Children.Add(welcomeActions);
        BuildLayersWorkspace(workspace,root);
        var statusBar=new Grid{Background=B("PanelBrush")};statusBar.RowDefinitions.Add(new(){Height=GridLength.Auto});statusBar.RowDefinitions.Add(new(){Height=new GridLength(3)});statusBar.RowDefinitions.Add(new(){Height=new GridLength(39)});Grid.SetRow(statusBar,3);root.Children.Add(statusBar);
        regionWorkSummary.Foreground=B("MutedBrush");statusBar.Children.Add(regionWorkSummary);
        progress.Foreground=B("AccentBrush");Grid.SetRow(progress,1);statusBar.Children.Add(progress);
        var statusLine=new DockPanel{Margin=new(16,0,12,0)};Grid.SetRow(statusLine,2);statusBar.Children.Add(statusLine);
        cancelButton=Button(L.Get("DooRIY"),CancelOperation);cancelButton.Padding=new(10,3,10,3);cancelButton.Visibility=Visibility.Collapsed;DockPanel.SetDock(cancelButton,Dock.Right);statusLine.Children.Add(cancelButton);
        elapsed.VerticalAlignment=VerticalAlignment.Center;elapsed.Foreground=B("MutedBrush");elapsed.Margin=new(15,0,12,0);DockPanel.SetDock(elapsed,Dock.Right);statusLine.Children.Add(elapsed);
        InitializeGpuMemory(statusLine);
        progressCount.Foreground=B("AccentBrush");DockPanel.SetDock(progressCount,Dock.Right);statusLine.Children.Add(progressCount);
        status.VerticalAlignment=VerticalAlignment.Center;status.TextTrimming=TextTrimming.CharacterEllipsis;status.Foreground=B("MutedBrush");statusLine.Children.Add(status);
        worker.Progress+=(message,current,total,completedLayers,totalLayers,regionWork)=>Dispatcher.InvokeAsync(()=>UpdateWorkerProgress(message,current,total,completedLayers,totalLayers,regionWork));
        Grid.SetRowSpan(fileProgress,4);
        fileProgress.Margin=new(0,64,0,0);
        Panel.SetZIndex(fileProgress,100);
        root.Children.Add(fileProgress);
        fileProgress.Cancel.Click+=(_,_)=>CancelOperation();
        timer.Tick+=(_,_)=>UpdateElapsedTime();
        graph.Edited+=processing=>{MarkEdited(processing);RefreshList();RefreshInspector();};
        graph.TextEdited+=processing=>MarkEdited(processing, "prompt:"+graph.SelectedNode);
        graph.TextEditCommitted+=()=>
        {
            editGroup=null;
            Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{RefreshList();RefreshInspector();}));
        };
        graph.Selected+=id=>
        {
            selectedFolderId=null;
            if(document?.Layers.Any(l=>l.Id==id)==true)
            {selectedLayerId=id;selectedOutputId=null;RefreshList();UpdatePreview();}
            RefreshInspector();
        };
        InitializeNodePreview();
        imageCanvas.ImageLoadFailed+=error=>L.Set(status,"Text",L.Concat(L.Get("CJxl9W"),error.Message));
        imageCanvas.ImageClicked+=SelectOutputFromCanvas;
        graph.Hint+=message=>L.Set(status, "Text", message);
        graph.LoadPromptRequested+=LoadPromptList;
        graph.SavePromptRequested+=SavePromptList;
        graph.ViewChanged+=()=>{UpdateZoom();if(document!=null && !dirty){dirty=true;UpdateWindowTitle();}};imageCanvas.ViewChanged+=UpdateZoom;
        isolate.Click+=(_,_)=>{RefreshList();UpdatePreview();};
        filter.TextChanged+=(_,_)=>RefreshList();
        layerList.SelectionChanged+=(_,_)=>
        {
            if(rebuilding)return;
            if(mode=="Art")
            {
                if(layerList.SelectedItem is ListBoxItem {Tag:SourceLayer art})
                {artLayerId=art.Id;RefreshPaintPanel();inspectorTabs.SelectedItem=paintTab;UpdatePreview();}
                return;
            }
            if(layerList.SelectedItem is ListBoxItem {Tag:ReconstructionAttachment p} && p.Effects.FirstOrDefault(f=>f.Kind=="reconstruction") is {} fx){InspectReconstruction(p,fx);return;}
            if(layerList.SelectedItem is ListBoxItem {Tag:ReconstructionAttachment attachment} &&
                document?.Layers.Find(l=>l.Reconstructions.Contains(attachment)) is {} owner)
            {
                SelectLayerRow(owner);inspectedPatch=attachment.Id;RefreshInspector();UpdatePreview();return;
            }
            if(layerList.SelectedItem is ListBoxItem {Tag:LayerEffect effect}){
                if(document?.Layers.SelectMany(l=>l.Reconstructions).FirstOrDefault(p=>p.Effects.Contains(effect)) is {} patch && effect.Kind=="reconstruction")InspectReconstruction(patch,effect);
                return;
            }
            if(inspectedPatch!=null)LeaveEffectInspector();
            selectedFolderId=null;
            if(layerList.SelectedItem is ListBoxItem {Tag:LayerFolder folder}) {selectedFolderId=folder.Id;selectedLayerId=folder.SourceLayerId;selectedOutputId=null;}
            if(layerList.SelectedItem is ListBoxItem {Tag:SourceLayer source}) SelectLayerRow(source);
            if(layerList.SelectedItem is ListBoxItem {Tag:CutLayer output}) {selectedLayerId=output.LayerId;selectedOutputId=output.Id;}
            if(layerList.SelectedItem is ListBoxItem {Tag:string group}) {selectedLayerId=group;selectedOutputId=null;}
            UpdatePreview();RefreshInspector();
        };
        layerList.MouseDoubleClick+=(_,_)=>{if(mode=="Art")return;isolate.IsChecked=true;UpdatePreview();if(focusOnIsolate.IsChecked==true)FitSelection();};
        PreviewMouseDown+=(_,_)=>
        {
            if(regionAcquisitionPopup.IsOpen && !regionAcquisitionButton.IsMouseOver)regionAcquisitionPopup.IsOpen=false;
            if(exportSettingsPopup.IsOpen && !exportSettingsButton.IsMouseOver)exportSettingsPopup.IsOpen=false;
            if(bezierCurveSettingsPopup.IsOpen && !bezierCurveSettingsButton.IsMouseOver)bezierCurveSettingsPopup.IsOpen=false;
        };
        DragOver+=PreviewImageFileDrop;
        Drop+=HandleFileDrop;
        Closed+=(_,_)=>{SaveLayerPanelLayout();timer.Stop();UiPerformance.ExportSession();shuttingDown=true;EndLiveRendering();fxRenderer?.Dispose();previewRenderer?.Dispose();comparisonWorker?.Dispose();worker.Dispose();};
        SetMode("Source");UpdateControls();RefreshInspector();L.Set(status, "Text", L.Get("AkcCPk"));
    }
    private MenuItem AddMenu(ContextMenu menu,string label,Action action,bool whenIdle=false)
    {
        var item=L.With(new MenuItem{}, "Header", label);
        item.Click+=(_,_)=>action();
        menu.Opened+=(_,_)=>item.IsEnabled=!whenIdle || !busy;
        menu.Items.Add(item);
        return item;
    }
    private void ShowAbout()=>new AboutWindow(LicenseDocuments.LoadSamLicense()){Owner=Shell}.ShowDialog();
    private async Task OpenPsd()
    {
        var dialog=new OpenFileDialog{Title=L.Get("ARn6WR"),Multiselect=true,Filter=L.Get("AcutOf")};
        if(dialog.ShowDialog(Shell)==true)await Shell.OpenFiles(dialog.FileNames);
    }
    private async Task OpenProject()
    {
        var dialog=new OpenFileDialog{Title=L.Get("BXLUt0"),Multiselect=true,Filter=L.Get("CfDSUh")};
        if(dialog.ShowDialog(Shell)==true)await Shell.OpenFiles(dialog.FileNames);
    }
    internal async Task<bool> CanReplace()
    {
        if(!dirty || document==null)return true;
        var result=MessageBox.Show(Shell,L.Get("DO6gGS"),TabName,MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
        if(result==MessageBoxResult.Cancel)return false;
        if(result==MessageBoxResult.Yes){await SaveProject(false);return !dirty;}
        return true;
    }
    public async Task OpenPath(string path)
    {
        if(IsPng(path))
        {
            await RunBusy(L.Get("ImgImp"),token=>ImportImage(path,Path.GetFileNameWithoutExtension(path),token),filePath:path);
            return;
        }
        if(busy || !await CanReplace())return;
        bool isProject=Path.GetExtension(path).Equals(".cuttr",StringComparison.OrdinalIgnoreCase);
        if(!isProject && !new[]{".psd",".psb"}.Contains(Path.GetExtension(path).ToLowerInvariant())){ShowError(L.Get("AbYIoA"));return;}
        await RunBusy(isProject?L.Get("Ekpmdd"):L.Get("BDBnam"),async token=>
        {
            string operation=legacyLayerTest?(isProject?"load":"import"):(isProject?"load_workspace":"import_workspace");
            var loaded=await worker.Send<Document>(operation,path:path,token:token);
            token.ThrowIfCancellationRequested();
            fileProgress.FinishStage(L.Get("AxFiV0"));
            await Dispatcher.Yield(DispatcherPriority.Background);
            folderRequestKey=null;folderGeneration++;folderPixels.Clear();expandedFx.Clear();editingPatchShape=null;
            foreach(var patch in loaded.Layers.SelectMany(l=>l.Reconstructions))expandedFx.Add(patch.Id);
            samWindow?.Close();samWindow=null;EndLiveRendering();document=loaded;OpenedPath=Path.GetFullPath(path);pendingWorkspaceEdge=null;outlinedCuts.Clear();outlinedKey=null;failedOutlineKey=null;projectPath=isProject?path:null;dirty=false;undo.Clear();redo.Clear();
            imageCanvas.RequestFit();layerThumbnails.Clear();
            selectedLayerId=(loaded.LayerWorkspace?loaded.Layers.LastOrDefault(l=>l.HasPixels && l.Kind!="group"):null)?.Id??loaded.Layers.FirstOrDefault()?.Id;
            selectedOutputId=null;isolate.IsChecked=false;showMask=false;selectedFolderId=null;collapsedGroups.Clear();filter.Clear();
            if(loaded.LayerWorkspace)regionPoints.IsChecked=true;
            graph.Bind(loaded);SetMode(isProject?loaded.Mode:"Source");
            snapshot=CaptureSnapshot();dirty=false;
            L.Set(status, "Text", L.Format("EkNdZn", loaded.SourceName, loaded.Layers.Count, loaded.Width, loaded.Height));
            RememberRecentFile(path);
            if(isProject)AppLog.Write("Project",$"Opened: {Path.GetFullPath(path)}");
        },filePath:path);
        if(mode=="Output" && !EditingLayers)await EnsureOutput();
    }
    private async Task RunBusy(string message,Func<CancellationToken,Task> action,bool allowEditing=false,bool waitForImages=true,string? filePath=null)
    {
        if(busy)return;
        AppLog.Write("App",$"Started: {L.InvariantText(message)}");
        busy=true;backgroundCalculation=allowEditing;cancellation=new();
        Exception? failure=null;
        var previousFocus=filePath!=null ? Keyboard.FocusedElement as UIElement : null;
        try
        {
            ResetRegionProgress();estimatedProgress=null;watch.Restart();timer.Start();UpdateElapsedTime();L.Set(status, "Text", message);progressCount.Visibility=Visibility.Collapsed;progress.Value=0;progress.IsIndeterminate=true;
            cancelButton.IsEnabled=toolbarCancelButton.IsEnabled=true;
            cancelButton.Visibility=toolbarCancelButton.Visibility=Visibility.Visible;
            if(filePath!=null)
            {
                mainMenu.IsEnabled=false;
                fileProgress.Begin(message,filePath);
                UpdateElapsedTime();
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
            cancellation.Token.ThrowIfCancellationRequested();
            UpdateControls();UpdateCanvasRegions();
            await FlushReconstruction();
            cancellation.Token.ThrowIfCancellationRequested();
            await action(cancellation.Token);
            if(waitForImages)await imageCanvas.WaitForImagesAsync();
            AppLog.Write("App",$"Completed: {L.InvariantText(message)} ({watch.Elapsed.TotalSeconds:F2}s)");
        }
        catch(OperationCanceledException)
        {
            string operation=L.InvariantText(message);
            AppLog.Write("App",$"Cancelled: {operation} ({watch.Elapsed.TotalSeconds:F2}s)");
            L.Set(status,"Text",L.Get(operation.StartsWith("Saving",StringComparison.Ordinal) ||
                operation.StartsWith("Exporting",StringComparison.Ordinal)?"ApQAAH":"CSYZtQ"));
        }
        catch(Exception error){L.Set(status, "Text", L.Concat(L.Get("CJxl9W"),error.Message));App.LogException(error,message);if(App.IsTestRun)throw;failure=error;}
        finally
        {
            watch.Stop();timer.Stop();ResetRegionProgress();estimatedProgress=null;UpdateElapsedTime();
            busy=false;backgroundCalculation=false;cancellation.Dispose();cancellation=null;
            progress.IsIndeterminate=false;progress.Value=0;progressCount.Visibility=Visibility.Collapsed;
            cancelButton.Visibility=toolbarCancelButton.Visibility=Visibility.Collapsed;
            if(filePath!=null){fileProgress.Visibility=Visibility.Collapsed;mainMenu.IsEnabled=true;}
            UpdateControls();UpdateCanvasRegions();
            if(previousFocus is {IsVisible:true,IsEnabled:true})previousFocus.Focus();
        }
        if(failure!=null)ShowError(failure.Message);
    }
    private async void CancelOperation()
    {
        if(fittingSession && fitSessionId is {} session)
        {
            worker.SendFitControl(session,"cancel");
            return;
        }
        if(cancellation is not {} pending || pending.IsCancellationRequested)return;
        if(fileProgress.IsVisible)
        {
            if(!fileProgress.Cancel.IsEnabled)return;
            fileProgress.FinishStage(L.Get("AxFiCn"));
        }
        cancelButton.IsEnabled=toolbarCancelButton.IsEnabled=false;
        // Killing a process tree may take time; cancellation callbacks must not
        // execute synchronously on the WPF dispatcher.
        try { await pending.CancelAsync(); }
        catch(Exception error) { App.LogException(error,"Cancelling operation"); }
    }
    private void ShowError(string message)=>MessageBox.Show(Shell,message,"Cuttr",MessageBoxButton.OK,MessageBoxImage.Warning);
    private void ShowLogTerminal()
    {
        var existing=Application.Current.Windows.OfType<LogTerminalWindow>().FirstOrDefault();
        if(existing!=null){if(existing.WindowState==WindowState.Minimized)existing.WindowState=WindowState.Normal;existing.Activate();}
        else new LogTerminalWindow{Owner=Shell}.Show();
    }
    public void SetMode(string value)
    {
        if(!ShowLegacyLayerControls && value=="Nodes")value="Source";
        if(value=="Art" && (!EditingLayers || ShowLegacyLayerControls))value="Source";
        bool enteringArt=mode!="Art" && value=="Art";
        if(mode!=value)CancelPaintGesture();
        if(mode!=value && inspectedPatch!=null)LeaveEffectInspector();
        bool enteringOutput=mode!="Output" && value=="Output";
        bool enteringNodes=mode!="Nodes" && value=="Nodes";
        mode=value is "Source" or "Nodes" or "Output" or "Art"?value:"Source";
        if(mode=="Art")ChooseArtSource();
        inspectorTab.Visibility=mode=="Art"?Visibility.Collapsed:Visibility.Visible;
        if(mode=="Output")
        {
            layerPromptsOpen=false;
            if(enteringOutput && EditingLayers && isolate.IsChecked==true){isolate.IsChecked=false;imageCanvas.RequestFit();}
            if(EditingLayers && document!.Layers.Any(l=>l.Id==selectedLayerId && l.IsLatent)){selectedLayerId=null;isolate.IsChecked=false;}
        }
        UpdateLayerPromptWidth();
        if(document?.LayerFolders.FirstOrDefault(f=>f.Id==selectedFolderId) is {} selectedFolder && selectedFolder.Scope!=(mode=="Output" && !EditingLayers?"Output":"Source"))selectedFolderId=null;
        if(document!=null)document.Mode=mode;
        if(enteringNodes && selectedFolderId==null && document?.Layers.Any(l=>l.Id==selectedLayerId)==true)
            graph.Select(selectedLayerId);
        graph.Visibility=mode=="Nodes" && document!=null?Visibility.Visible:Visibility.Collapsed;
        imageCanvas.Visibility=mode!="Nodes" && document!=null?Visibility.Visible:Visibility.Collapsed;
        welcome.Visibility=document==null?Visibility.Visible:Visibility.Collapsed;
        nodeActions.Visibility=mode=="Nodes" && document!=null?Visibility.Visible:Visibility.Collapsed;
        isolate.Visibility=mode is "Nodes" or "Art"?Visibility.Collapsed:Visibility.Visible;
        focusOnIsolate.IsEnabled=mode is not ("Nodes" or "Art");
        foreach(var (name,button) in modeButtons)
        {
            button.Background=B(name==mode?"HighlightFill":"PanelBrush");button.Foreground=B(name==mode?"HighlightInk":"MutedBrush");
            button.Visibility=(ShowLegacyLayerControls?name=="Art":name=="Nodes")?Visibility.Collapsed:Visibility.Visible;
            string label=ModeLabel(name);
            L.Set(modeCaptions[name],"Text",label);
            Identify(button,label);L.Set(button,"ToolTip",label);
        }
        if(!ShowLegacyLayerControls)
        {
            inspectorTabs.Items.Remove(curveEditorTab);if(inspectorTabs.SelectedItem==null)inspectorTabs.SelectedItem=inspectorTab;
        }
        else if(!inspectorTabs.Items.Contains(curveEditorTab))inspectorTabs.Items.Add(curveEditorTab);
        UpdatePreview();RefreshList();RefreshInspector();UpdateZoom();UpdateControls();
        if(enteringArt)inspectorTabs.SelectedItem=paintTab;
        if(enteringOutput && !EditingLayers && !busy)
            Dispatcher.BeginInvoke(new Action(async ()=>await EnsureOutput()),DispatcherPriority.Background);
    }
    private Button? samPreviewButton;
    private readonly Dictionary<string,TextBlock> modeCaptions=[];
    private string ModeLabel(string name)=>!ShowLegacyLayerControls && name is "Source" or "Output"
        ? L.Get(name=="Source"?"TbWork":"BkeB8L") : L.Mode(name);
    private SamPreviewWindow? samWindow;
    private void UpdateControls()
    {
        using var timing = UiPerformance.Measure("control refresh");
        RefreshLayerPrompts();
        UpdateMaskSettingsState();
        RefreshRecipe();
        regionAcquisitionButton.Visibility=ShowLegacyLayerControls?Visibility.Visible:Visibility.Collapsed;
        if(samPreviewButton!=null){samPreviewButton.Visibility=ShowLegacyLayerControls?Visibility.Collapsed:Visibility.Visible;samPreviewButton.IsEnabled=document!=null && !busy;}
        legacyMaskOptions.Visibility=ShowLegacyLayerControls?Visibility.Visible:Visibility.Collapsed;
        UpdateExportSettingsState();
        imageCanvas.IsBusy=busy;
        foreach(var button in lockedButtons)button.IsEnabled=!busy;
        graph.IsEnabled=!InteractionBlocked;layerList.IsEnabled=layerOrderViews.IsEnabled=!InteractionBlocked;layerInspector.IsEnabled=inspector.IsEnabled=curveEditor.IsEnabled=!InteractionBlocked;
        foreach(var settings in inspector.Children.OfType<LayerEffectPanel>())settings.IsEnabled=!busy;
        if(fillerPage.Content is ScrollViewer fillerOptions)fillerOptions.IsEnabled=!busy || curveRenderLayerId!=null;
        UpdateCalculationButtons();
        UpdateRegionDeleteButtons();
        if(regionDetails!=null)regionDetails.IsEnabled=!busy || curveRenderLayerId!=null;
        UpdateRegionTools();
        nodeActions.IsEnabled=!InteractionBlocked;
        foreach(var button in layerEditButtons){button.IsEnabled=!busy && document!=null && !OutputWorkspace && mode!="Art";button.Visibility=OutputWorkspace || mode=="Art"?Visibility.Collapsed:Visibility.Visible;}
        foreach(var button in modeButtons.Values)button.IsEnabled=!InteractionBlocked;
        modeButtons["Art"].IsEnabled=EditingLayers && !InteractionBlocked;
        undoButton.IsEnabled=document!=null && !busy && undo.Count>0;
        redoButton.IsEnabled=document!=null && !busy && redo.Count>0;
        exportButton.IsEnabled=!busy && ProjectSettingsValid && (EditingLayers
            ? document!.Layers.Any(layer=>layer.HasPixels && layer.Kind!="group")
            : document is{HasProcessed:true,OutputStale:false} && document.Outputs.Count>0 && OutlinePreviewReady);
        saveButton.IsEnabled=!busy && document!=null && ProjectSettingsValid;
        UpdateMenuState();
        UpdateWindowTitle();
        L.Set(panelTitle, "Text", mode=="Art"?L.Get("ArtSrc"):!ShowLegacyLayerControls?ModeLabel(mode):mode=="Output"?L.Get("BkeB8L"):L.Get("DXIXtj"));
        L.Set(stateLabel, "Text", document==null?L.Get("DIl1kJ"):EditingLayers?L.Format("BlyNum", document.Layers.Count(l=>l.Kind!="group")):document.OutputStale?L.Get("Asc8dP"):document.HasProcessed?L.Concat(L.Format("B8g5Pl", document.Outputs.Count, document.Results.Count(r=>r.Status=="No mask")),(document.Metrics?.ArtifactLayers>0?L.Format("DCHcs9", document.Metrics.ArtifactLayers):"")):L.Format("D79OoZ", document.Layers.Count(l=>l.Cut)));
        stateLabel.Visibility=OutputWorkspace?Visibility.Collapsed:Visibility.Visible;
        stateLabel.Foreground=B(!EditingLayers && document?.OutputStale==true?"WarningBrush":"MutedBrush");
        QueueOutlinePreview();
        QueueNodePreview();
    }
    private void UpdateWindowTitle()
    {
        if(document==null){Caption=WorkingVersion.Identity;documentLabel.Text="";Shell.UpdateHeader(this);return;}
        var source = string.IsNullOrWhiteSpace(document.SourceName) ? document.Name : document.SourceName;
        var details = $"{document.Width} × {document.Height}{(dirty ? " *" : "")}";
        documentLabel.Text = $"{source} · {details}";
        var filename = projectPath == null ? source : Path.GetFileName(projectPath);
        Caption = $"{WorkingVersion.Identity} · {filename} · {details}";
        Shell.UpdateHeader(this);
    }
    private string? editGroup;
    private long lastGroupedEdit;
    private void MarkEdited(bool processing, string? group = null)
    {
        if(document==null || rebuilding)return;
        bool merge = group != null && group == editGroup && Environment.TickCount64-lastGroupedEdit < 750;
        editGroup = group; lastGroupedEdit = Environment.TickCount64;
        // Edits queued behind one pixel rebuild share the last rendered undo checkpoint.
        if(snapshot.Length>0 && !merge && curveRenderLayerId==null){undo.Push(snapshot);TrimRegionHistory();}
        redo.Clear();dirty=true;if(processing && !EditingLayers)document.OutputStale=true;snapshot=CaptureSnapshot();UpdateControls();
        if(processing)UpdateCanvasRegions();
    }
    private void Undo()
    {
        editGroup=null;
        if(busy || undo.Count==0 || document==null)return;
        redo.Push(CaptureSnapshot());Restore(undo.Pop());
    }
    private void Redo()
    {
        editGroup=null;
        if(busy || redo.Count==0 || document==null)return;
        undo.Push(CaptureSnapshot());Restore(redo.Pop());
    }
    private void Restore(string value)
    {
        document=Json.Decode<Document>(value);snapshot=CaptureSnapshot();dirty=true;graph.Bind(document);SetMode(document.Mode);RefreshList();UpdatePreview();UpdateControls();
    }
    public void ApplyExamplePrompts()
    {
        if(document==null || busy)return;
        // Reuse the preset nodes when this action is invoked more than once.
        var body=document.PromptLists.FirstOrDefault(p=>p.Name=="Body parts");
        var head=document.PromptLists.FirstOrDefault(p=>p.Name=="Head details");
        if(body==null){body=new(){Name="Body parts",Text=string.Join('\n',Presets.Body),X=40,Y=40};document.PromptLists.Add(body);}
        if(head==null){head=new(){Name="Head details",Text=string.Join('\n',Presets.Head),X=40,Y=500};document.PromptLists.Add(head);}
        foreach(var layer in document.Layers)
        {
            var target=layer.Name=="head"?head:new[]{"schoolUniform","sportX","sport","latex"}.Contains(layer.Name)?body:null;
            if(target==null)continue;
            layer.Cut=true;
            document.Connections.RemoveAll(c=>c.LayerId==layer.Id && c.PromptListId!=target.Id);
            if(!document.Connections.Any(c=>c.LayerId==layer.Id && c.PromptListId==target.Id))document.Connections.Add(new(){LayerId=layer.Id,PromptListId=target.Id});
        }
        graph.Bind(document);graph.Arrange();MarkEdited(true);RefreshList();L.Set(status, "Text", L.Get("DZS2un"));
    }
    private async Task ProcessDocument(bool forceRebuildOutputLayers=false, bool recalculateRegions=false)
    {
        if(document==null || busy || !MaskFieldsValid)return;
        var request=Json.Decode<Document>(Json.Encode(document));
        await RunBusy(L.Get("DnUIrN"),async token=>
        {
            var outputRequest=request;
            if(recalculateRegions)
            {
                var targets=RegionTargetLayers().Select(layer=>layer.Id).ToHashSet();
                var regionRequest=Json.Decode<Document>(Json.Encode(request));
                foreach(var layer in regionRequest.Layers)layer.Cut=targets.Contains(layer.Id);
                if(targets.Count>0)
                {
                    var regions=await SendCalculation("create_editable_regions",regionRequest,token,new{regionOutline=Preferences.Current.RegionOutline});
                    outputRequest=Json.Decode<Document>(Json.Encode(request));
                    foreach(var id in targets)
                    {
                        MergeRegions(outputRequest.SourceRegions,regions.SourceRegions,id);
                        MergeRegions(outputRequest.PartRegions,regions.PartRegions,id);
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            if(recalculateRegions)ResetRegionProgress();
            var updated=await SendCalculation(forceRebuildOutputLayers?"rebuild_outputs":"process",outputRequest,token,new{regionOutline=Preferences.Current.RegionOutline});
            token.ThrowIfCancellationRequested();
            if(updated.Results.Any(r=>r.Id==selectedOutputId && r.Status=="Artifact")){selectedOutputId=null;showMask=false;}
            ApplyCalculatedOutput(request,updated);dirty=true;redo.Clear();UpdatePreview();RefreshList();snapshot=CaptureSnapshot();
            if(mode=="Output")RefreshInspector();
            var m=updated.Metrics!;L.Set(status, "Text", L.Format("CwSJEn", m.Masks, m.Generated, m.Reused, m.Shared, updated.Results.Count(r=>r.Status=="No mask")));
            if(m.CoverageVerified)L.Set(status, "Text", L.Concat(L.Read(status, "Text"),L.Get("CDQ7F7")));
            if(m.ArtifactLayers>0)L.Set(status, "Text", L.Concat(L.Read(status, "Text"),L.Format("AC0Cwr", m.ArtifactLayers, m.ArtifactPixels)));
        },allowEditing:true);
    }

    // Convert saved source curves to cuts without acquiring or refitting regions.
    private async Task RecalculateOutputLayers()
    {
        if(document==null || busy || !MaskFieldsValid)return;
        await ProcessDocument(forceRebuildOutputLayers:true);
    }

    private async Task SaveProject(bool saveAs)
    {
        if(Keyboard.FocusedElement is TextBox { Uid:"LayerName" })Keyboard.ClearFocus();
        if(document==null || busy || !ProjectSettingsValid)return;
        var path=projectPath;
        if(path==null || saveAs)
        {
            var dialog=new SaveFileDialog{Title=L.Get("D6kkep"),Filter=L.Get("CfDSUh"),DefaultExt=".cuttr",FileName=path==null?document.Name+".cuttr":Path.GetFileName(path),InitialDirectory=path==null?null:Path.GetDirectoryName(path),AddExtension=true};
            if(dialog.ShowDialog(Shell)!=true)return;path=dialog.FileName;
        }
        await SaveTo(path);
    }
    private async Task SaveTo(string path)
    {
        if(document==null || !ProjectSettingsValid)return;
        path=Path.GetFullPath(path);
        if(Shell.HasOtherDocumentAt(this,path))
        {
            ShowError(L.Get("TabDup"));
            return;
        }
        FileInfo? saved=null;
        var timer=new Stopwatch();
        await RunBusy(L.Get("DArLXE"),async token=>
        {
            timer.Start();
            await worker.Send<JsonElement>("save",document,path,token);
            timer.Stop();
            saved=new FileInfo(path);
            projectPath=path;dirty=false;snapshot=CaptureSnapshot();L.Set(status, "Text", L.Concat(L.Get("CwrdgN"),path));
            RememberRecentFile(path);
        },filePath:path,waitForImages:false);
        if(saved?.Exists==true) ShowSaveSummary(saved,timer.Elapsed);
    }

    private Window? saveSummary;
    private void ShowSaveSummary(FileInfo file, TimeSpan elapsed)
    {
        saveSummary?.Close();
        var window=new Window {Owner=Shell,Width=480,SizeToContent=SizeToContent.Height,
            ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        LicenseWindowParts.ApplyTheme(window);
        L.Set(window,"Title",L.Get("SvDone"));
        var panel=new StackPanel {Margin=new(18)};
        window.Content=panel;
        panel.Children.Add(Text(L.Format("SvSize",file.Length/1048576d,file.Length),14));
        panel.Children.Add(Text(L.Format("SvTime",elapsed.TotalSeconds),14));
        panel.Children.Add(Text(L.Get("SvPath"),12));
        panel.Children.Add(new TextBox {Text=file.FullName,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Margin=new(0,4,0,12)});
        var close=Button(L.Get("SvOkay"),window.Close);
        close.IsDefault=true;
        panel.Children.Add(close);
        window.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape)window.Close();};
        window.Closed+=(_,_)=>saveSummary=null;
        saveSummary=window;
        window.Show();
    }
    private async Task ExportDialog()
    {
        if(document==null || !ProjectSettingsValid)return;
        var dialog=new SaveFileDialog{Title=L.Get(EditingLayers?"DCm3MR":"Eb5N7L"),Filter=L.Get("ECoTvA"),DefaultExt=".psd",AddExtension=true,FileName=document.Name+(EditingLayers?"":"-outlined")+".psd"};
        if(dialog.ShowDialog(Shell)!=true)return;
        await ExportTo(dialog.FileName);
    }
    private async Task ExportTo(string path)
    {
        if(document==null || !ProjectSettingsValid)return;
        await RunBusy(L.Get(EditingLayers?"BlyExp":"EFoXdt"),async token=>
        {
            var result=await worker.Send<JsonElement>(EditingLayers?"export":"export_outlined",document,path,token);
            L.Set(status, "Text", L.Format("CjL7QM", result.GetProperty("layers").GetInt32(), Path.GetFileName(path)));
            string pathLabel=result.GetProperty("path").GetString()??path;
            L.Set(status, "ToolTip", EditingLayers?pathLabel:L.Format("BPNHYd", pathLabel));
        },filePath:path,waitForImages:false);
    }
    private void RefreshInspector()
    {
        RefreshPaintPanel();
        RefreshLayerPrompts();
        QueueNodePreview();
        RefreshMaskSettings();
        RefreshExportSettings();
        inspector.Children.Clear();
        bool keepNameEditor=mode=="Source" && selectedFolderId==null && inspectedPatch==null &&
            layerHeader.Children.Count>=2 && layerHeader.Children[1] is TextBox {Tag:SourceLayer owner} &&
            owner.Id==selectedLayerId && document?.Layers.Contains(owner)==true;
        if(keepNameEditor)layerHeader.Children.RemoveRange(2,layerHeader.Children.Count-2);
        else layerHeader.Children.Clear();
        commonAreaOutline=null;
        foreach (var page in layerPages.Items.OfType<TabItem>())
            ((ScrollViewer)page.Content).Content=null;
        inspectScroll.Visibility=Visibility.Visible;
        if(!keepNameEditor)layerInspector.Visibility=Visibility.Collapsed;
        anchorDetails=null;
        updateAnchorActions=null;
        inspectorOutlineButton=inspectorFillerButton=null;
        curveEditor.Children.Clear();
        inspectorRegions=null;regionDetails=null;editDomain=null;
        if(document==null)
        {
            inspector.Children.Add(HelpIcon(L.Get("AVSzH8")));
            curveEditor.Children.Add(Text(L.Get("RCur02"),13,"MutedBrush"));return;
        }
        if(mode=="Art")return;
        if(EditingLayers && mode!="Nodes")
        {
            if(mode=="Source" && ShowReconstructionInspector())return;
            if(mode=="Source" && ShowFolderInspector())return;
            if(selectedFolderId==null && document.Layers.Find(l=>l.Id==selectedLayerId && l.Kind!="group") is {} selected)
                ShowLayerRelationships(selected);
            return;
        }
        curveEditor.Children.Add(Text(L.Get("RCur02"),13,"MutedBrush"));
        if(ShowFolderInspector())return;
        var prompt=mode=="Nodes"?document.PromptLists.FirstOrDefault(p=>p.Id==graph.SelectedNode):null;
        if(prompt!=null)
        {
            inspector.Children.Add(Text(prompt.Name,16,"PromptBrush"));
            inspector.Children.Add(Text(L.Format("Ct0OgR", prompt.Prompts.Length, document.Connections.Count(c=>c.PromptListId==prompt.Id)),12,"MutedBrush"));
            inspector.Children.Add(BuildPromptListFileActions(prompt));
            var duplicate=Button(L.Get("Cv1OFk"),()=>graph.DuplicateSelection());duplicate.Margin=new(0,12,0,5);inspector.Children.Add(duplicate);
            inspector.Children.Add(Button(L.Get("B4qpJk"),()=>graph.DeleteSelection()));
            inspector.Children.Add(Button(L.Get("Dfsz9b"),()=>OpenPromptCollections(prompt.Id)));
            inspector.Children.Add(Text(L.Get("DDW8lT"),12,"MutedBrush"));
            RenderNodePreview();inspector.Children.Add(nodePreviewPanel);return;
        }
        var layer=document.Layers.FirstOrDefault(l=>l.Id==selectedLayerId);
        if(layer!=null)
        {
            if(!EditingLayers || layer.Kind=="group")inspector.Children.Add(Text(layer.Name,16));
            inspector.Children.Add(Text(L.Format("AhBbth", layer.Width, layer.Height, L.Kind(layer.Kind)),12,"MutedBrush"));
            if(mode!="Output")
            {
                if(EditingLayers)
                {
                    if(layer.Kind!="group")BuildLayerWorkspaceActions(layer);
                }
                else
                {
                    var check=L.With(new CheckBox{IsChecked=layer.Cut,IsEnabled=layer.HasPixels}, "Content", L.Get("EpegdU"));Identify(check,L.Get("DvYhCB"));
                    check.Click+=(_,_)=>{layer.Cut=check.IsChecked==true;MarkEdited(true);graph.Rebuild();RefreshList();};inspector.Children.Add(check);
                }
                var showNodes=Button(L.Get("EQhoES"),()=>{SetMode("Nodes");graph.Select(layer.Id);graph.Fit();});showNodes.Margin=new(0,2,0,8);inspector.Children.Add(showNodes);
            }
            else if(selectedOutputId!=null && document.Results.FirstOrDefault(r=>r.Id==selectedOutputId) is{} result)
            {
                inspector.Children.Add(Text(result.Label,14,"AccentBrush"));
                inspector.Children.Add(Text(result.IsUnlabeled?L.Format("EZINPv", result.OriginalPixels):L.Format("Cx7qh7", L.Status(result.Status), result.Confidence),12,"MutedBrush"));
                if(result.IsUnlabeled)
                    inspector.Children.Add(Text(L.Get("CHz2V9"),12,"MutedBrush"));
                if(result.IslandCount>1)
                    inspector.Children.Add(Text(L.Format("AsoVtj", result.IslandIndex, result.IslandCount, result.Prompt),12,"MutedBrush"));
                if(result.MergedDetections>0)
                    inspector.Children.Add(Text(L.Format("DYVxdc", result.MergedDetections),12,"MutedBrush"));
                if(ShowingOutlined && result.Status=="Ready" && !result.IsUnlabeled)
                    inspector.Children.Add(Text(L.Get("ELqbJ3"),12,"AccentBrush"));
                if(result.RemovedPixels>0)
                    inspector.Children.Add(Text(result.Status=="Shared"?L.Get("Ch5Uzq"):
                        L.Format("BsN1G6", (ShowingOutlined?L.Get("DvozUg"):""), result.RemovedPixels, result.OriginalPixels-result.RemovedPixels),12,"MutedBrush"));
                if(result.Mask!=null)
                {
                    var maskView=L.With(new CheckBox{IsChecked=showMask}, "Content", L.Get("DVaH6f"));Identify(maskView,L.Get("DVaH6f"));
                    maskView.Click+=(_,_)=>{showMask=maskView.IsChecked==true;UpdatePreview();};inspector.Children.Add(maskView);
                }
            }
        }
        if(layer is {Kind:not "group"} && (layer.HasPixels || EditingLayers) && mode!="Output")BuildRegionInspector(layer);
        var thresholdTitle=Text(L.Format("BwEyUh", document.Threshold),12);thresholdTitle.Margin=new(0,10,0,0);inspector.Children.Add(thresholdTitle);
        var threshold=new Slider{Minimum=.01,Maximum=.99,Value=document.Threshold,TickFrequency=.01,IsSnapToTickEnabled=true,Margin=new(0,8,0,8)};Identify(threshold,L.Get("DLx3vN"));
        threshold.ValueChanged+=(_,_)=>{document.Threshold=Math.Round(threshold.Value,2);L.Set(thresholdTitle, "Text", L.Format("BwEyUh", document.Threshold));MarkEdited(true);RefreshList();};inspector.Children.Add(threshold);
        var split=L.With(new CheckBox{IsChecked=document.SplitIslands,Margin=new(0,4,0,8)}, "Content", L.Get("EpUByS"));Identify(split,L.Get("EpUByS"));
        L.Set(split, "ToolTip", L.Get("AiJVDw"));
        split.Click+=(_,_)=>{document.SplitIslands=split.IsChecked==true;MarkEdited(true);};inspector.Children.Add(split);
        inspector.Children.Add(Text(L.Get("EOnk3d"),11,"MutedBrush"));
    }
    private bool LayerIsVisible(SourceLayer layer)
    {
        if(layer.IsLatent || !layer.Visible || !SourceFolderVisible(layer))return false;
        var visited=new HashSet<string>();
        while(layer.ParentId!=null && visited.Add(layer.Id))
        {var parent=document!.Layers.FirstOrDefault(l=>l.Id==layer.ParentId);if(parent==null)break;if(!parent.Visible || !SourceFolderVisible(parent))return false;layer=parent;}
        return true;
    }
    private async Task SetSourceVisibility(SourceLayer source, bool visible)
    {
        if(document==null || InteractionBlocked || source.IsLatent)return;
        if(EditingLayers || document.SourcePsd==null || source.IsImportedImage){source.Visible=visible;MarkEdited(false);RefreshList();UpdatePreview();return;}
        if(busy)return;
        bool previous=source.Visible, committed=false;
        source.Visible=visible;
        try
        {
            await RunBusy(L.Get("B9SM9p"),async token=>
            {
                var result=await worker.Send<JsonElement>("preview",document,token:token);
                document.SourcePreview=result.GetProperty("image").GetString();
                committed=true;MarkEdited(false);UpdatePreview();L.Set(status, "Text", L.Get("DNV8lg"));
            });
        }
        finally {if(!committed)source.Visible=previous;RefreshList();}
    }
    private void UpdatePreview(bool fit=false)
    {
        if(document==null)return;
        if(mode=="Art")
        {
            var art=ArtSource;
            imageCanvas.SetImages(art==null?[]:[new ImageItem(worker.Asset(art.Image),new Rect(art.Left,art.Top,art.Width,art.Height),Id:art.Id)],
                document.Width,document.Height,fit,[]);
            L.Set(viewTitle,"Text",art?.Name??L.Get("ArtSrc"));UpdateCanvasRegions();return;
        }
        if(mode=="Nodes"){L.Set(viewTitle, "Text", L.Get("AfLOEZ"));UpdateCanvasRegions();return;}
        var selectedOnly=isolate.IsChecked==true;
        IEnumerable<ImageItem> items;
        if(mode=="Output" && !EditingLayers)
        {
            items=document.Outputs.Where(o=>selectedOnly?OutputInIsolation(o):OutputIsVisible(o))
                .Select(DisplayCut).OfType<CutLayer>()
                .Select(o=>new ImageItem(worker.Asset(o.Image!),new Rect(o.Left,o.Top,o.Width,o.Height),Id:o.Id));
            L.Set(viewTitle, "Text", document.OutputStale?L.Get("EFcTt2"):document.HasProcessed?L.Format("ANlQWn", document.Outputs.Count):L.Get("DBXTvp"));
            if(ShowingOutlined)
                L.Set(viewTitle, "Text", document.OutputStale?L.Get("BC7ZBl"):!MaskFieldsValid?L.Get("Cc9foV"):OutlinePreviewReady?L.Format("C1fJZV", document.Outputs.Count):failedOutlineKey==CurrentOutlineKey() && !busy?L.Get("DDSbV2"):L.Get("DM1Pw6"));
            if(showMask && selectedOutputId!=null && document.Results.FirstOrDefault(r=>r.Id==selectedOutputId) is{} selectedMask && DisplayCut(selectedMask) is{Mask:not null} maskResult && document.Layers.FirstOrDefault(l=>l.Id==maskResult.LayerId) is{} maskSource)
            {
                items=[new ImageItem(worker.Asset(maskResult.Mask),new Rect(maskSource.Left,maskSource.Top,maskSource.Width,maskSource.Height),Id:maskResult.Id)];
                L.Set(viewTitle, "Text", L.Format("BUR0AP", (ShowingOutlined?L.Get("BvqrIF"):L.Get("BC9i8U")), maskResult.LayerName, maskResult.Label));
            }
        }
        else
        {
            var sourcePreview=!selectedOnly && !EditingLayers?document.SourcePreview:null;
            var layers=EditingLayers?WorkspaceLayersInOrder():document.Layers;
            var visibleLayers=layers.Where(l=>selectedOnly?(EditingLayers?VisibleInIsolation(l):selectedFolderId!=null?!l.IsLatent && l.Kind!="group" && SourceInFolder(l,selectedFolderId):l.Id==selectedLayerId):l.Kind!="group" && LayerIsVisible(l))
                .Where(l=>sourcePreview==null || l.IsImportedImage);
            items=EditingLayers ? CompositePreview(visibleLayers,selectedOnly) : visibleLayers.Select(l=>new ImageItem(worker.Asset(l.Image),new Rect(l.Left,l.Top,l.Width,l.Height),Id:EditingLayers?l.Id:null));
            if(sourcePreview!=null)
                items=items.Prepend(new ImageItem(worker.Asset(sourcePreview),new Rect(0,0,document.Width,document.Height)));
            L.Set(viewTitle, "Text", $"{document.SourceName} · {document.Width} × {document.Height}");
        }
        if(selectedOnly)L.Set(viewTitle, "Text", L.Concat(L.Read(viewTitle, "Text"),L.Get("CXE8i4")));
        imageCanvas.SetImages(items,document.Width,document.Height,fit,
            selectedOnly || OutputWorkspace?Enumerable.Empty<SelectionItem>():SelectedLayerOutlines());
        UpdateCanvasRegions();
    }
    private IEnumerable<SelectionItem> SelectedLayerOutlines()
    {
        if(document==null)yield break;
        if(mode=="Output")
        {
            if(selectedOutputId==null || document.Outputs.FirstOrDefault(c=>c.Id==selectedOutputId) is not{} original ||
                (!showMask && !OutputIsVisible(original)) || DisplayCut(original) is not{} cut)yield break;
            if(showMask && cut.Mask is not null && document.Layers.FirstOrDefault(l=>l.Id==cut.LayerId) is{} source)
                yield return new(worker.Asset(cut.Mask),new(source.Left,source.Top,source.Width,source.Height),true);
            else if(cut.Image is not null)
                yield return new(worker.Asset(cut.Image),new(cut.Left,cut.Top,cut.Width,cut.Height));
            yield break;
        }
        IEnumerable<SourceLayer> layers;
        if(selectedFolderId!=null)
            layers=document.Layers.Where(l=>l.Kind!="group" && SourceInFolder(l,selectedFolderId));
        else if(document.Layers.FirstOrDefault(l=>l.Id==selectedLayerId) is not{} root)
            yield break;
        else if(root.Kind!="group")
        {
            if(EditingLayers && root.LayerOutline!=null)yield break;
            layers=[root];
        }
        else
        {
            bool DescendsFrom(SourceLayer layer)
            {
                var visited=new HashSet<string>();
                while(layer.ParentId!=null && visited.Add(layer.Id))
                {
                    if(layer.ParentId==root.Id)return true;
                    var parent=document.Layers.FirstOrDefault(l=>l.Id==layer.ParentId);
                    if(parent==null)return false;
                    layer=parent;
                }
                return false;
            }
            layers=document.Layers.Where(l=>l.Kind!="group" && DescendsFrom(l));
        }
        foreach(var layer in layers.Where(l=>!l.IsLatent && !string.IsNullOrEmpty(l.Image)))
            yield return new(worker.Asset(layer.Image),new(layer.Left,layer.Top,layer.Width,layer.Height));
    }
    private IEnumerable<Rect> SelectedLayerBounds()
    {
        if(document==null)yield break;
        if(mode=="Output")
        {
            IEnumerable<CutLayer> selected=selectedFolderId!=null
                ? document.Outputs.Where(c=>c.FolderId==selectedFolderId)
                : selectedOutputId!=null
                    ? document.Outputs.Where(c=>c.Id==selectedOutputId)
                    : document.Outputs.Where(c=>c.LayerId==selectedLayerId);
            foreach(var cut in selected.Select(DisplayCut).OfType<CutLayer>())yield return new(cut.Left,cut.Top,cut.Width,cut.Height);
            yield break;
        }
        if(selectedFolderId!=null)
        {
            foreach(var layer in document.Layers.Where(l=>l.Kind!="group" && SourceInFolder(l,selectedFolderId)))
                yield return new(layer.Left,layer.Top,layer.Width,layer.Height);
            yield break;
        }
        var root=document.Layers.FirstOrDefault(l=>l.Id==selectedLayerId);
        if(root==null)yield break;
        if(root.Kind!="group")
        {
            yield return new(root.Left,root.Top,root.Width,root.Height);
            yield break;
        }
        bool DescendsFrom(SourceLayer layer,string parentId)
        {
            var visited=new HashSet<string>();
            while(layer.ParentId!=null && visited.Add(layer.Id))
            {
                if(layer.ParentId==parentId)return true;
                var parent=document.Layers.FirstOrDefault(l=>l.Id==layer.ParentId);
                if(parent==null)return false;
                layer=parent;
            }
            return false;
        }
        foreach(var layer in document.Layers.Where(l=>l.Kind!="group" && DescendsFrom(l,root.Id)))
            yield return new(layer.Left,layer.Top,layer.Width,layer.Height);
    }
    private void FitSelection()
    {
        if(document==null)return;
        if(mode=="Output")
        {
            var bounds=Rect.Empty;foreach(var box in SelectedLayerBounds())bounds.Union(box);
            if(!bounds.IsEmpty)imageCanvas.FitSelection(bounds);return;
        }
        if(selectedFolderId!=null)
        {
            IEnumerable<Rect> bounds=mode=="Output"?document.Outputs.Where(c=>c.FolderId==selectedFolderId).Select(c=>new Rect(c.Left,c.Top,c.Width,c.Height)):document.Layers.Where(l=>SourceInFolder(l,selectedFolderId)).Select(l=>new Rect(l.Left,l.Top,l.Width,l.Height));
            var combined=Rect.Empty;foreach(var box in bounds)combined.Union(box);if(!combined.IsEmpty)imageCanvas.FitSelection(combined);return;
        }
        if(selectedOutputId!=null && document.Outputs.FirstOrDefault(o=>o.Id==selectedOutputId) is{} cut) imageCanvas.FitSelection(new(cut.Left,cut.Top,cut.Width,cut.Height));
        else if(document.Layers.FirstOrDefault(l=>l.Id==selectedLayerId) is{} layer)
        {
            if(EditingLayers && layer.LayerOutline is {} outline && imageCanvas.FitRegion(outline.Id))return;
            imageCanvas.FitSelection(new(layer.Left,layer.Top,layer.Width,layer.Height));
        }
    }
    private void Zoom(double factor){if(mode=="Nodes")graph.ZoomBy(factor);else imageCanvas.ZoomBy(factor);}
    private void FitView(){if(mode=="Nodes")graph.Fit();else imageCanvas.Fit();}
    private void UpdateZoom()=>L.Set(zoomLabel, "Text", L.Format("EUgQW1", (mode=="Nodes"?graph.Zoom:imageCanvas.Zoom)));
    internal void HandleKeys(object sender,KeyEventArgs e)
    {
        var key=e.Key==Key.System?e.SystemKey:e.Key;
        if(fileProgress.IsVisible)
        {
            if(key==Key.Escape)CancelOperation();
            if(key==Key.Tab && fileProgress.Cancel.IsEnabled)fileProgress.Cancel.Focus();
            e.Handled=key is not (Key.Space or Key.Enter) || !fileProgress.Cancel.IsKeyboardFocused;
            return;
        }
        if(HandlePaintKey(key,e.OriginalSource)){e.Handled=true;return;}
        if(key==Key.Escape && (regionAcquisitionPopup.IsOpen || exportSettingsPopup.IsOpen || bezierCurveSettingsPopup.IsOpen))
        {regionAcquisitionPopup.IsOpen=false;exportSettingsPopup.IsOpen=false;bezierCurveSettingsPopup.IsOpen=false;e.Handled=true;return;}
        if(HandleProjectShortcut(key,Keyboard.Modifiers)){e.Handled=true;return;}
        if(key==Key.Delete && Keyboard.Modifiers==ModifierKeys.None && mode!="Nodes" &&
            e.OriginalSource is not (TextBoxBase or PasswordBox) && !imageCanvas.IsEditingRegion &&
            (!busy || curveRenderLayerId!=null) && (imageCanvas.SelectedVertices.Count>0 || imageCanvas.PickingContours) &&
            imageCanvas.DeleteRegionSelection()){e.Handled=true;return;}
        if(busy && e.Key==Key.Escape)
        {
            if(imageCanvas.IsEditingRegion && imageCanvas.IsKeyboardFocusWithin)return;
            CancelOperation();e.Handled=true;return;
        }
        if(InteractionBlocked)
        {
            if(mode!="Nodes" && key==Key.F && Keyboard.Modifiers==ModifierKeys.None && e.OriginalSource is not TextBox)
            {FitView();e.Handled=true;}
            return;
        }
        if(e.OriginalSource is not TextBox && HandleLayerShortcut(key,Keyboard.Modifiers)){e.Handled=true;return;}
        if(Keyboard.Modifiers==ModifierKeys.Control)
        {
            if(e.Key==Key.V && e.OriginalSource is not (TextBoxBase or PasswordBox))
            {if(!busy && !OutputWorkspace)_=PasteImage();e.Handled=true;}
            if(e.Key==Key.O){if(!busy)_=OpenPsd();e.Handled=true;}
            if(e.Key==Key.S){_=SaveProject(false);e.Handled=true;}
            if(e.OriginalSource is not TextBox && e.Key==Key.Z){Undo();e.Handled=true;}
            if(e.OriginalSource is not TextBox && e.Key==Key.Y){Redo();e.Handled=true;}
        }
        if(e.OriginalSource is TextBox || Keyboard.Modifiers!=ModifierKeys.None)return;
        if(e.Key==Key.F){FitView();e.Handled=true;}
        if(e.Key==Key.D1)SetMode("Source");if(e.Key==Key.D2)SetMode(ShowLegacyLayerControls?"Nodes":"Output");if(e.Key==Key.D3)SetMode(ShowLegacyLayerControls?"Output":"Art");
    }
    private void ShowCommandWiki()
    {
        var dialog=new Window{Owner=Shell,Title=L.Get("WkHome"),Width=Math.Min(960,SystemParameters.WorkArea.Width),
            Height=Math.Min(760,SystemParameters.WorkArea.Height),WindowStartupLocation=WindowStartupLocation.CenterOwner};
        LicenseWindowParts.ApplyTheme(dialog);
        dialog.Content=new CommandWiki{Margin=new Thickness(16)};
        dialog.ShowDialog();
    }

    private void ShowHelp()
    {
        var dialog=new Window{Owner=Shell,Title=L.Get("EauzEu"),Width=720,Height=580,
            WindowStartupLocation=WindowStartupLocation.CenterOwner};
        LicenseWindowParts.ApplyTheme(dialog);
        dialog.Content=new TextBox{Text=L.Get("AzdfmS")+"\n\n"+AboutWindow.PromptList(),
            IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Margin=new(12),Padding=new(12),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        dialog.ShowDialog();
    }
}
