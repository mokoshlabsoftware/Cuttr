using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace Cuttr.App;

internal partial class EditorWindow : Window
{
    private readonly Grid editors = new();
    private readonly TabControl tabs = new() { Height = 32, Margin = new(0,32,36,0), VerticalAlignment = VerticalAlignment.Top };
    private readonly Dictionary<MainWindow,TabItem> headers = [];
    private readonly SemaphoreSlim openQueue = new(1,1);
    private readonly bool legacyLayerTest;
    private bool approved;
    internal bool ConfirmingClose { get; private set; }
    internal MainWindow? Active { get; private set; }
    internal RecentFiles Recent { get; set; } = new(App.IsTestRun ? null : RecentFiles.SettingsPath);

    public EditorWindow(bool legacyLayerTest=false)
    {
        this.legacyLayerTest=legacyLayerTest;
        Width=1420; Height=920; MinWidth=1080; MinHeight=700;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Icon=BitmapFrame.Create(new Uri("pack://application:,,,/Cuttr.App;component/Assets/Cuttr.ico"));
        InitializeWindowDragging();
        var layout=new Grid();
        layout.Children.Add(editors);
        tabs.Template=(ControlTemplate)FindResource("DocumentTabStrip");
        AutomationProperties.SetName(tabs,L.Get("TabDoc"));
        layout.Children.Add(tabs);
        var gear=new Button { Content=Controls.SheetIcon.For("settings",18), Width=36, Height=32,
            Padding=new(0), Margin=new(0,32,0,0), HorizontalAlignment=HorizontalAlignment.Right,
            VerticalAlignment=VerticalAlignment.Top, ToolTip=L.Get("CmMenu") };
        AutomationProperties.SetName(gear,L.Get("CmMenu"));
        gear.Click+=(_,_)=>new CommonSettingsWindow { Owner=this }.ShowDialog();
        layout.Children.Add(gear);
        Content=layout;
        tabs.PreviewMouseWheel+=(_,e)=>
        {
            if(tabs.Template.FindName("TabScroll",tabs) is ScrollViewer scroll && scroll.ScrollableWidth>0)
            {
                scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset-e.Delta);
                e.Handled=true;
            }
        };
        tabs.SelectionChanged+=(_,e)=>
        {
            if(e.OriginalSource==tabs && tabs.SelectedItem is TabItem {Tag:MainWindow editor}) ActivateTab(editor);
        };
        StateChanged+=(_,_)=>
        {
            Active?.UpdateWindowControls();
            if(WindowState==WindowState.Normal)ScheduleWindowBoundsCheck();
        };
        Deactivated+=(_,_)=>Active?.LeaveDocument();
        PreviewKeyDown+=(_,e)=>
        {
            if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key==Key.Tab)
            {
                int offset=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?-1:1;
                tabs.SelectedIndex=(tabs.SelectedIndex+offset+tabs.Items.Count)%tabs.Items.Count;
                e.Handled=true;
            }
            else if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.W && Active!=null)
            {
                e.Handled=true;
                _=CloseTab(Active);
            }
            else Active?.HandleKeys(this,e);
        };
        Closing+=CheckClose;
        Closed+=(_,_)=>{foreach(var editor in headers.Keys.ToArray())editor.ReleaseDocument();};
        AddTab();
    }

    internal bool HasOtherDocumentAt(MainWindow current,string path) =>
        headers.Keys.Any(e=>e!=current && string.Equals(e.DocumentPath,path,StringComparison.OrdinalIgnoreCase));

    private MainWindow AddTab()
    {
        var editor=new MainWindow(this,legacyLayerTest) { Focusable=true };
        var label=new TextBlock { VerticalAlignment=VerticalAlignment.Center, MaxWidth=240, TextTrimming=TextTrimming.CharacterEllipsis };
        var close=new Button { Content=Controls.SheetIcon.For("close",11), Padding=new(4,0,4,0), Margin=new(7,0,0,0) };
        L.Set(close,"ToolTip",L.Get("TabCls"));
        AutomationProperties.SetName(close,L.Get("TabCls"));
        close.Click+=async (_,e)=>{e.Handled=true;await CloseTab(editor);};
        var header=new StackPanel { Orientation=Orientation.Horizontal };
        header.Children.Add(label);
        header.Children.Add(close);
        var tab=new TabItem { Tag=editor, Header=header, Padding=new(10,3,4,3) };
        headers.Add(editor,tab);
        editors.Children.Add(editor);
        tabs.Items.Add(tab);
        tabs.SelectedItem=tab;
        UpdateHeader(editor);
        return editor;
    }

    internal void UpdateHeader(MainWindow editor)
    {
        if(!headers.TryGetValue(editor,out var tab))return;
        var label=(TextBlock)((Panel)tab.Header).Children[0];
        label.Text=editor.TabName;
        tab.ToolTip=editor.DocumentPath;
        AutomationProperties.SetName(tab,label.Text);
        if(Active==editor)Title=editor.Caption;
    }

    private void ActivateTab(MainWindow editor)
    {
        if(Active is {} old && old!=editor)
        {
            old.LeaveDocument();
            old.Visibility=Visibility.Collapsed;
        }
        Active=editor;
        editor.Visibility=Visibility.Visible;
        editor.RefreshRecentFilesMenu();
        editor.UpdateWindowControls();
        Title=editor.Caption;
        headers[editor].BringIntoView();
        editor.Focus();
    }

    internal async Task OpenFiles(IEnumerable<string> paths)
    {
        await openQueue.WaitAsync();
        try
        {
            foreach(var input in paths)
            {
                if(ConfirmingClose || approved || Active==null)return;
                string path=Path.GetFullPath(input);
                // PNG is an image layer import into the currently selected document.
                if(Path.GetExtension(path).Equals(".png",StringComparison.OrdinalIgnoreCase))
                {
                    await Active.OpenPath(path);
                    continue;
                }
                var existing=headers.Keys.FirstOrDefault(e=>string.Equals(e.DocumentPath,path,StringComparison.OrdinalIgnoreCase));
                if(existing!=null)
                {
                    tabs.SelectedItem=headers[existing];
                    if(path.EndsWith(".cuttr",StringComparison.OrdinalIgnoreCase))AppLog.Write("Project",$"Opened: {path}");
                    continue;
                }
                var editor=Active.HasDocument || Active.IsBusy ? AddTab() : Active;
                try { await editor.OpenPath(path); }
                finally { if(!editor.HasDocument && headers.Count>1)RemoveTab(editor); }
            }
        }
        finally { openQueue.Release(); }
    }

    internal async Task CloseTab(MainWindow editor)
    {
        if(ConfirmingClose || !headers.ContainsKey(editor))return;
        if(editor.IsBusy){tabs.SelectedItem=headers[editor];editor.ShowBusyCloseStatus();return;}
        ConfirmingClose=true;
        try
        {
            tabs.SelectedItem=headers[editor];
            if(await editor.CanReplace())
            {
                RemoveTab(editor);
                if(headers.Count==0)AddTab();
            }
        }
        finally { ConfirmingClose=false; }
    }

    private void RemoveTab(MainWindow editor)
    {
        var tab=headers[editor];
        int index=tabs.Items.IndexOf(tab);
        if(Active==editor && tabs.Items.Count>1)tabs.SelectedIndex=index==0?1:index-1;
        if(Active==editor)Active=null;
        tabs.Items.Remove(tab);
        editors.Children.Remove(editor);
        headers.Remove(editor);
        editor.ReleaseDocument();
    }

    private void CheckClose(object? sender,CancelEventArgs e)
    {
        if(approved)return;
        if(headers.Keys.FirstOrDefault(editor=>editor.IsBusy) is {} busy)
        {
            tabs.SelectedItem=headers[busy];
            busy.ShowBusyCloseStatus();
            e.Cancel=true;
            return;
        }
        if(ConfirmingClose){e.Cancel=true;return;}
        var dirty=headers.Keys.Where(editor=>editor.NeedsConfirmation).ToArray();
        if(dirty.Length==0)return;
        e.Cancel=true;
        ConfirmingClose=true;
        Dispatcher.BeginInvoke(new Action(async ()=>
        {
            try
            {
                foreach(var editor in dirty)
                {
                    tabs.SelectedItem=headers[editor];
                    if(!await editor.CanReplace())return;
                }
                approved=true;
                Close();
            }
            finally { ConfirmingClose=false; }
        }));
    }
}
