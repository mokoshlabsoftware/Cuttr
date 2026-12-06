using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Cuttr.App;

public partial class MainWindow
{
    private async Task ChooseModelDivision(SourceLayer? source)
    {
        if(source==null || source.IsLatent || !CanDivide(source))return;
        var dialog=new Window {Owner=Shell,Width=610,Height=455,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        LicenseWindowParts.ApplyTheme(dialog);
        L.Set(dialog,"Title",L.Get("MpCmd1"));
        var root=new DockPanel {Margin=new(12)};
        dialog.Content=root;
        var footer=new StackPanel();
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var toolbar=new DockPanel();
        DockPanel.SetDock(toolbar,Dock.Top);root.Children.Add(toolbar);
        var help=HelpIcon(L.Get("MpHelp"));DockPanel.SetDock(help,Dock.Right);toolbar.Children.Add(help);
        var list=new StackPanel();
        var rows=new List<(TextBox Name,string? Path,string? RegionId,Button Fill)>();
        var remainder=new TextBox {Text=source.Name+" - "+L.Get("MpRest")};
        Button FillPicker()
        {
            Button? choose=null;
            choose=Button(L.Get("MpFill"),()=>{
                var picker=new OpenFileDialog{Title=L.Get("MpFill"),Filter=L.Get("BlyMfl")};
                if(picker.ShowDialog(dialog)!=true)return;
                choose!.Tag=picker.FileName;choose.Content=Path.GetFileName(picker.FileName);
                choose.ToolTip=picker.FileName;
            });
            return choose;
        }
        var restRow=new DockPanel();var restFill=FillPicker();DockPanel.SetDock(restFill,Dock.Right);
        restRow.Children.Add(restFill);restRow.Children.Add(remainder);
        footer.Children.Add(Text(L.Get("MpRest"),12));footer.Children.Add(restRow);
        var apply=Button(L.Get("MpCmd1"),()=>dialog.DialogResult=true);footer.Children.Add(apply);
        void Validate()
        {
            var names=rows.Select(r=>r.Name.Text.Trim()).Append(remainder.Text.Trim()).ToArray();
            apply.IsEnabled=rows.Count>=1 && names.All(s=>s.Length>0) && names.Distinct(StringComparer.OrdinalIgnoreCase).Count()==names.Length;
        }
        void AddRow(string label,string? path,string? regionId)
        {
            var row=new DockPanel{Margin=new(0,4,0,0)};
            var name=new TextBox{Text=label,ToolTip=path??label};
            var fill=FillPicker();
            var item=(name,path,regionId,fill);
            void Move(int offset)
            {
                int i=rows.IndexOf(item), next=i+offset;
                if(next<0 || next>=rows.Count)return;
                rows.RemoveAt(i);rows.Insert(next,item);
                list.Children.Remove(row);list.Children.Insert(next,row);
            }
            var remove=Button("×",()=>{rows.Remove(item);list.Children.Remove(row);Validate();});
            Identify(remove,L.Get("MpRemv"));
            var later=Button("↓",()=>Move(1),L.Get("MpDown"));
            var earlier=Button("↑",()=>Move(-1),L.Get("MpUp01"));
            foreach(var button in new[]{remove,later,earlier,fill})
            {
                DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);
            }
            row.Children.Add(name);list.Children.Add(row);rows.Add(item);
            name.TextChanged+=(_,_)=>Validate();Validate();
        }
        var add=Button(L.Get("MpAddM"),()=>{
            var picker=new OpenFileDialog{Title=L.Get("MpAddM"),Multiselect=true,Filter=L.Get("BlyMfl")};
            if(picker.ShowDialog(dialog)==true)
                foreach(string path in picker.FileNames)AddRow(Path.GetFileNameWithoutExtension(path),path,null);
        });
        DockPanel.SetDock(add,Dock.Left);toolbar.Children.Add(add);
        var regions=LayerRegions(source).Where(r=>!r.Deleted && !r.IsAlpha && r.Contours.Count>0).ToList();
        if(regions.Count>0)
        {
            var choices=new ComboBox();
            choices.Items.Add(L.Get("MpRegn"));
            foreach(var region in regions)choices.Items.Add(region.DisplayName??region.Prompt);
            choices.SelectedIndex=0;
            choices.SelectionChanged+=(_,_)=>{
                if(choices.SelectedIndex<=0)return;
                var region=regions[choices.SelectedIndex-1];
                if(rows.All(r=>r.RegionId!=region.Id))AddRow(region.DisplayName??region.Prompt,null,region.Id);
                choices.SelectedIndex=0;
            };
            toolbar.Children.Add(choices);
        }
        root.Children.Add(new ScrollViewer{Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        remainder.TextChanged+=(_,_)=>Validate();Validate();
        if(dialog.ShowDialog()!=true)return;
        var masks=rows.Select(r=>new {name=r.Name.Text.Trim(),path=r.Path,regionId=r.RegionId,
            fillShape=r.Fill.Tag is string p?new {path=p}:null}).ToArray();
        var current=document!;
        await RunBusy(L.Get("MpCmd1"),async token=>{
            var result=await worker.Send<DivisionResult>("divide_model",current,token:token,options:new{
                layerId=source.Id,masks,remainderName=remainder.Text.Trim(),alphaMagnetPx=rows.All(row=>row.RegionId==null)?CommonSettings.Current.AlphaMagnetPx:0,
                CommonSettings.Current.OutlineExpansionPx,CommonSettings.Current.FillDefaults,
                CommonSettings.Current.JointBlurPx,CommonSettings.Current.JointScalePercent,
                remainderFill=restFill.Tag is string p?new {path=p}:null,
                islandAreaPercent=Preferences.Current.IslandAreaPercent,minLoopArea=Preferences.Current.MinimumLoopArea});
            token.ThrowIfCancellationRequested();
            document=result.Document;
            var step=document.RecipeSteps![^1];
            var selection=document.Layers.Single(l=>l.Id==step.Outputs[0].Id);
            filter.Clear();
            foreach(var folder in FolderLineage(selection.FolderId))collapsedGroups.Remove(folder.Id);
            SelectLayerRow(selection);graph.Bind(document);MarkEdited(false);SetMode("Source");
            L.Set(status,"Text",L.Format("MpDone",step.Outputs.Count,result.RemainderIslandCount));
        });
        RefreshInspector();
    }
}
