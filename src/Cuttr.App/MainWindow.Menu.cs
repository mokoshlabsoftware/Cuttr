using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Cuttr.App;

public partial class MainWindow
{
    private readonly Menu mainMenu = new();
    private RecentFiles recentFiles { get => Shell.Recent; set => Shell.Recent=value; }
    private readonly MenuItem recentFilesMenu = new();
    private sealed record RecentFileHeader(string Path, string Modified = "—");
    private int recentMenuGeneration;
    private readonly List<(MenuItem Item, Func<bool> Enabled)> menuStates = [];

    private FrameworkElement BuildTitleBar()
    {
        var titleBar = new DockPanel { Background = B("PanelBrush"), LastChildFill = true };
        windowDragBar = titleBar;
        var controls = BuildWindowControls();
        DockPanel.SetDock(controls, Dock.Right);
        titleBar.Children.Add(controls);
        var brand = Text(WorkingVersion.Identity, 14, "TextBrush");
        brand.FontWeight = FontWeights.SemiBold;
        brand.VerticalAlignment = VerticalAlignment.Center;
        brand.Margin = new(12, 0, 12, 0);
        DockPanel.SetDock(brand, Dock.Right);
        titleBar.Children.Add(brand);
        titleBar.Children.Add(new Controls.SheetIcon{Kind="scissors",Width=22,Height=22,Margin=new(12,0,8,0)});
        mainMenu.Background = B("PanelBrush");
        mainMenu.Foreground = B("TextBrush");
        mainMenu.VerticalAlignment = VerticalAlignment.Stretch;
        Identify(mainMenu, L.Get("AAAMn0"));
        titleBar.Children.Add(mainMenu);
        MenuItem Top(string id)
        {
            var item = L.With(new MenuItem { Style = (Style)FindResource("TopLevelMenuItemStyle") }, "Header", L.Get(id));
            Identify(item, L.Get(id));
            mainMenu.Items.Add(item);
            return item;
        }
        var file = Top("AAAMn1");
        AddCommand(file, L.Get("BkpS8j"), async () => await OpenPsd(), "Ctrl+O", () => !busy);
        AddCommand(file, L.Get("C14hRY"), async () => await OpenProject(), "Ctrl+Alt+O", () => !busy);
        L.Set(recentFilesMenu, "Header", L.Get("AAAMr0"));
        Identify(recentFilesMenu, L.Get("AAAMr0"));
        recentFilesMenu.SubmenuOpened += async (_, e) =>
        {
            if (e.OriginalSource == recentFilesMenu) await RefreshRecentModificationTimes();
        };
        file.Items.Add(recentFilesMenu);
        menuStates.Add((recentFilesMenu, () => !busy));
        RefreshRecentFilesMenu();
        file.Items.Add(new Separator());
        AddCommand(file, L.Get("DxuDEA"), async () => await SaveProject(false), "Ctrl+S", () => saveButton.IsEnabled);
        AddCommand(file, L.Get("CvDfPd"), async () => await SaveProject(true), "Ctrl+Alt+S", () => saveButton.IsEnabled);
        AddCommand(file, L.Get("DCm3MR"), async () => await ExportDialog(), enabled: () => exportButton.IsEnabled);
        AddCommand(file, L.Get("DMnSlP"), () => Process.Start(new ProcessStartInfo("explorer.exe", Path.GetDirectoryName(projectPath!)!) { UseShellExecute = true }), enabled: () => projectPath != null);
        file.Items.Add(new Separator());
        AddCommand(file, L.Get("AefHa9"), ShowPreferences);
        file.Items.Add(new Separator());
        AddCommand(file, L.Get("TabCls"), async () => await Shell.CloseTab(this), "Ctrl+W");
        AddCommand(file, L.Get("AAAMn4"), Close);

        var view = Top("AAAMn2");
        foreach (var value in new[] { "Source", "Nodes", "Output" })
        {
            var item=AddCommand(view, L.Mode(value), () => SetMode(value), value == "Source" ? "1" : value == "Nodes" ? "2" : "3", () => !InteractionBlocked);
            if(value=="Nodes")legacyLayerCommands.Add(item);
            if(value=="Output")outputViewCommand=item;
            if(value=="Source")layerViewCommand=item;
        }
        artViewCommand=AddCommand(view,L.Mode("Art"),()=>SetMode("Art"),"3",()=>EditingLayers && !InteractionBlocked);
        view.Items.Add(new Separator());
        AddCommand(view, L.Get("AtzuTF"), FitView, "F");
        AddCommand(view, L.Get("DwavtY"), ActualSize);
        AddCommand(view, L.Get("D0G5Fa"), () => Zoom(1.25));
        AddCommand(view, L.Get("DWzKzw"), () => Zoom(.8));
        view.Items.Add(new Separator());
        AddCommand(view, L.Get("Da7NQi"), ToggleLayersPanel);
        var order=AddCommand(view,L.Get("ChOrdr"),()=>SetLayerOrderView(!creationOrder),
            enabled:()=>EditingLayers && mode=="Source");
        order.IsCheckable=true;order.IsChecked=creationOrder;
        view.SubmenuOpened+=(_,_)=>order.IsChecked=creationOrder;

        var layerMenu = Top("AAAMn5");
        AddCommand(layerMenu, L.Get("PstImg"), async () => await PasteImage(), "Ctrl+V", () => !busy && !OutputWorkspace);
        AddCommand(layerMenu,L.Get("D9Pd62"),()=>CreateLayerFolder(focusName:true),enabled:()=>!busy && document!=null && !OutputWorkspace);
        layerMenu.Items.Add(new Separator());
        legacyLayerCommands.Add(AddCommand(layerMenu, L.Get("LMrgDn"), () => _=MergeLayerDown(), "Ctrl+E", () => CanMergeLayerDown()));
        AddCommand(layerMenu,L.Get("DvCmd1"),()=>_=ChooseDivision(LayerPromptSource()),enabled:()=>CanDivide(LayerPromptSource()));
        AddCommand(layerMenu,L.Get("MpCmd1"),()=>_=ChooseModelDivision(LayerPromptSource()),
            enabled:()=>LayerPromptSource() is {IsLatent:false} layer && CanDivide(layer));
        AddCommand(layerMenu, L.Get("AyeDiv"), () => _=ChooseEyeDivision(LayerPromptSource()),
            enabled: () => LayerPromptSource() is { IsLatent: false } layer && CanDivide(layer));
        AddCommand(layerMenu,L.Get("AxFace"),()=>_=ChooseFaceExtract(LayerPromptSource()),
            enabled:()=>LayerPromptSource() is {IsLatent:false} layer && CanDivide(layer));
        foreach(var command in ExtractionCommands)
            AddCommand(layerMenu,L.Get(command),()=>_=ChooseExtractionPackage(LayerPromptSource(),command),
                enabled:()=>LayerPromptSource() is {IsLatent:false} layer && CanDivide(layer));
        AddCommand(layerMenu,L.Get("BlyEdt"),()=>
        {
            if(LayerPromptSource() is {} layer)EditLayerOutline(layer);
        },enabled:()=>!busy && EditingLayers && mode=="Source" && LayerPromptSource() is {IsInitialImage:false,LayerOutline:not null});

        var tools = Top("AAALg0");
        AddCommand(tools, L.Get("Baf3pH"), () => OpenPromptCollections(), enabled: () => !busy);
        tools.Items.Add(new Separator());
        legacyLayerCommands.Add(AddCommand(tools, L.Get("COut03"), async () => await RecalculateAllRegions(), enabled: () => !busy && RegionTargetLayers().Any(), tip: L.Get("RAll02")));
        legacyLayerCommands.Add(AddCommand(tools, L.Get("COut01"), () => _ = RecalculateOutputLayers(), enabled: () => !busy && document != null && MaskFieldsValid, tip: L.Get("COut02")));
        legacyLayerCommands.Add(AddCommand(tools, L.Get("COut04"), async () => await ProcessDocument(forceRebuildOutputLayers:true, recalculateRegions:true), enabled: () => !busy && document != null && MaskFieldsValid, tip: L.Get("COut05")));
        tools.Items.Add(new Separator());
        AddCommand(tools, L.Get("AAALg1"), ShowLogTerminal);
        var help = Top("AAAMn3");
        AddCommand(help, L.Get("WkHome"), ShowCommandWiki);
        AddCommand(help, L.Get("EBbNZy"), async () => await Shell.OpenFiles([BedGamesExample]), enabled: () => !busy);
        help.Items.Add(new Separator());
        AddCommand(help, L.Get("BciOSh"), ShowHelp);
        AddCommand(help, L.Get("CmdHlp"), async () => await RunBusy(L.Get("CmdHlp"), async token =>
        {
            var commands = await worker.Send<string>("command_help", token: token);
            AppLog.Write("Help", commands);
            ShowLogTerminal();
        }), enabled: () => !busy);
        AddCommand(help, L.Get("Cvqg9P"), ShowAbout);
        AddCommand(help, L.Get("AVerLg"), () => new AboutWindow(LicenseDocuments.LoadSamLicense(), showHistory: true) { Owner = Shell }.ShowDialog());

        documentLabel.VerticalAlignment = VerticalAlignment.Center;
        documentLabel.TextAlignment = TextAlignment.Center;
        documentLabel.Margin = new(16, 0, 10, 0);
        documentLabel.FontSize = 12;
        documentLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        documentLabel.Foreground = B("MutedBrush");

        titleBar.Children.Add(documentLabel);
        return titleBar;
    }

    private readonly List<MenuItem> legacyLayerCommands = [];
    private bool creationOrder=true;
    private MenuItem? layerViewCommand,outputViewCommand,artViewCommand;

    private MenuItem AddCommand(MenuItem parent, string label, Action action, string gesture = "", Func<bool>? enabled = null, string? tip = null)
    {
        var item = L.With(L.With(new MenuItem { InputGestureText = gesture }, "Header", label), "ToolTip", tip);
        Identify(item, label);
        item.Click += (_, e) =>
        {
            e.Handled = true;
            if (enabled?.Invoke() != false) action();
        };
        if (enabled != null) menuStates.Add((item, enabled));
        parent.Items.Add(item);
        return item;
    }

    private void UpdateMenuState()
    {
        foreach (var (item, enabled) in menuStates) item.IsEnabled = enabled();
        foreach (var item in legacyLayerCommands) item.Visibility=ShowLegacyLayerControls?Visibility.Visible:Visibility.Collapsed;
        if(artViewCommand!=null)artViewCommand.Visibility=ShowLegacyLayerControls?Visibility.Collapsed:Visibility.Visible;
        if(layerViewCommand!=null)
        {
            var label=ShowLegacyLayerControls?L.Mode("Source"):"Working layers";
            if(outputViewCommand!=null){L.Set(outputViewCommand,"Header",ShowLegacyLayerControls?L.Mode("Output"):"Output layers");outputViewCommand.InputGestureText=ShowLegacyLayerControls?"3":"2";}
            L.Set(layerViewCommand,"Header",label);Identify(layerViewCommand,label);
        }
        L.Set(documentLabel, "ToolTip", projectPath ?? document?.SourceName);
    }

    private void RememberRecentFile(string path)
    {
        recentFiles.Remember(path);
        RefreshRecentFilesMenu();
    }

    internal void RefreshRecentFilesMenu()
    {
        recentFilesMenu.Items.Clear();
        if (recentFiles.Paths.Count == 0)
        {
            recentFilesMenu.Items.Add(L.With(new MenuItem { IsEnabled = false }, "Header", L.Get("AAAMr1")));
            return;
        }
        foreach (var path in recentFiles.Paths)
        {
            // TextBlock keeps underscores in user filenames literal, and bounds long paths.
            var item = new MenuItem { Header = new RecentFileHeader(path), HeaderTemplate = (DataTemplate)FindResource("RecentPathHeader"), ToolTip = path, Tag = path };
            item.SetResourceReference(ForegroundProperty,"TextBrush");
            Identify(item, path);
            item.Click += async (_, e) => { e.Handled = true; await Shell.OpenFiles([path]); };
            recentFilesMenu.Items.Add(item);
        }
    }

    private async Task RefreshRecentModificationTimes()
    {
        int generation = ++recentMenuGeneration;
        var rows = recentFilesMenu.Items.OfType<MenuItem>().Where(item => item.Tag is string).ToArray();
        var culture = L.Language.Culture;
        await Task.WhenAll(rows.Select(async item =>
        {
            var path = (string)item.Tag;
            var modified = await Task.Run(() =>
            {
                var file = new FileInfo(path);
                return file.Exists ? file.LastWriteTime.ToString("g", culture) : "—";
            });
            if (generation == recentMenuGeneration)
                item.Header = new RecentFileHeader(path, modified);
        }));
    }

    private void ShowPreferences()
    {
        var existing = Application.Current.Windows.OfType<PreferencesWindow>().FirstOrDefault();
        if (existing != null) existing.Activate();
        else
        {
            var preferences=new PreferencesWindow { Owner = Shell };
            preferences.Closed+=(_,_)=>{RefreshRegionOutline();RefreshList();UpdateCanvasRegions();UpdateControls();RefreshInspector();};
            preferences.Show();
        }
    }

    private void ActualSize()
    {
        if (mode == "Nodes") graph.ZoomBy(1 / graph.Zoom);
        else imageCanvas.ActualSize();
    }

    private bool HandleProjectShortcut(Key key, ModifierKeys modifiers)
    {
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Alt))
        {
            if (key == Key.O) { if (!busy) _ = OpenProject(); return true; }
            if (key == Key.S) { if (!busy) _ = SaveProject(true); return true; }
        }
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.S)
        { if (!busy) _ = SaveProject(true); return true; }
        return false;
    }
}
