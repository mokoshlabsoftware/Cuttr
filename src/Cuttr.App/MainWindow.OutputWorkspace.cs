using System.Windows;
using System.Windows.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    private bool OutputWorkspace=>EditingLayers && mode=="Output";
    private void AddOutputWorkspaceRows(string search)
    {
        var doc=document!;
        bool Match(string name)=>name.Contains(search,StringComparison.OrdinalIgnoreCase);
        void Row(object tag,string name,int depth,string? image,bool visible,string? folderId=null)
        {
            var line=new DockPanel{MinHeight=28};
            if(folderId!=null)line.Children.Add(FolderFoldIcon(collapsedGroups.Contains(folderId),name,()=>
            {
                if(!collapsedGroups.Add(folderId))collapsedGroups.Remove(folderId);RefreshList();
            }));
            if(image!=null)line.Children.Add(Thumbnail(image));
            var title=Text(name,12);title.Opacity=visible?1:.5;line.Children.Add(title);
            LayerRow(tag,line,depth,name,(name,visible));
        }
        void Group(object tag,string id,string name,bool visible,List<LayerEffect> effects,int depth,bool parentMatch,Action children)
        {
            if(effects.Any(e=>e.Visible))
            {
                if(folderPixels.TryGetValue(id,out var composite) && composite==null)return;
                if(parentMatch || Match(name))Row(tag,name,depth,composite?.Image,visible);
                return;
            }
            Row(tag,name,depth,null,visible,id);
            if(!collapsedGroups.Contains(id) || search.Length>0)children();
        }
        void Add(LayerStack.Node node,int depth,bool parentMatch)
        {
            void Contents(string name)
            {
                foreach(var child in node.Children!.AsEnumerable().Reverse())
                    Add(child,depth+1,parentMatch||Match(name));
            }
            if(node.Owner is LayerFolder folder)
                Group(folder,folder.Id,folder.Name,folder.Visible,folder.Effects,depth,parentMatch,()=>Contents(folder.Name));
            else if(node.Owner is SourceLayer layer)
            {
                if(node.Children!=null)
                    Group(layer,layer.Id,layer.Name,layer.Visible,layer.Effects,depth,parentMatch,()=>Contents(layer.Name));
                else if(parentMatch || Match(layer.Name))
                    Row(layer,layer.Name,depth,layer.Thumbnail,LayerIsVisible(layer));
            }
        }
        foreach(var node in new LayerStack(doc).Tree.AsEnumerable().Reverse())Add(node,0,false);
    }
}
