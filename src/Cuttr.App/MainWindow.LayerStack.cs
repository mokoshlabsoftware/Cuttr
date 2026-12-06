namespace Cuttr.App;

public partial class MainWindow
{
    private LayerStack? listedStack;

    private void SetLayerOrderView(bool creation)
    {
        creationOrder=creation;
        RefreshList();
    }

    private bool CanDropLayer(object moving,object target)
    {
        if(listedStack==null)return CanMoveLayer(moving,target);
        return !InteractionBlocked && !IsInitialRow(moving) && !IsInitialRow(target) && listedStack.CanMove(moving,target);
    }

    private void MoveInStack(object moving,object target,bool inFront)
    {
        if(listedStack==null || !CanDropLayer(moving,target))return;
        var order=listedStack.Move(moving,target,inFront);
        if(order.SequenceEqual(listedStack.Order))return;
        document!.StackOrder=order;
        MarkEdited(false);RefreshList();UpdatePreview();
    }

    private void AddStackRows(string search)
    {
        listedStack=new LayerStack(document!);
        bool Match(string name)=>name.Contains(search,StringComparison.OrdinalIgnoreCase);
        bool Matches(LayerStack.Node node)=>node.Owner switch
        {
            SourceLayer layer=>Match(layer.Name) || node.Children?.Any(Matches)==true,
            LayerFolder folder=>Match(folder.Name) || node.Children?.Any(Matches)==true,
            _=>false
        };
        void Add(LayerStack.Node node,int depth,bool parentMatches)
        {
            if(!parentMatches && !Matches(node))return;
            if(node.Children==null && node.Owner is SourceLayer layer)
            {
                AddSourceRow(layer,depth);
                AddEffectRows(layer,depth+1);
                foreach(var patch in layer.Reconstructions)AddReconstructionRow(layer,patch,depth+1);
                return;
            }
            var children=node.Children!;
            var (id,name)=node.Owner switch
            {
                LayerFolder folder=>(folder.Id,folder.Name),
                SourceLayer group=>(group.Id,group.Name),
                _=>throw new InvalidOperationException()
            };
            if(node.Owner is LayerFolder f)
                AddFolderRow(f,name,f.Visible,children.Count,depth,()=>_=SetFolderVisible(f,!f.Visible));
            else if(node.Owner is SourceLayer group)
                AddFolderRow(group,name,group.Visible,children.Count,depth,()=>_=SetSourceVisibility(group,!group.Visible));
            AddEffectRows(node.Owner,depth+1);
            if(!collapsedGroups.Contains(id) || search.Length>0)
                foreach(var child in children.AsEnumerable().Reverse())Add(child,depth+1,parentMatches||Match(name));
        }
        foreach(var node in listedStack.Tree.AsEnumerable().Reverse())Add(node,0,false);
    }
}
