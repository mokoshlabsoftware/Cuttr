namespace Cuttr.App;

internal sealed class LayerStack
{
    internal sealed record Node(object Owner, List<Node>? Children)
    {
        internal IEnumerable<SourceLayer> Layers() => Children == null
            ? [(SourceLayer)Owner]
            : Children.SelectMany(child => child.Layers());
    }

    private readonly Dictionary<string, object> owners;
    internal List<string> Order { get; }
    internal List<Node> Tree { get; }

    internal LayerStack(Document doc)
    {
        owners = doc.Layers.Cast<object>().Concat(doc.LayerFolders).ToDictionary(Id);
        var children = doc.Layers.ToLookup(layer => layer.ParentId);
        var members = children[null].ToLookup(layer => layer.FolderId);
        var folders = doc.LayerFolders.Where(folder => folder.Scope == "Source").ToLookup(folder => folder.ParentFolderId);
        IEnumerable<SourceLayer> Layers(SourceLayer layer) => layer.Kind == "group"
            ? children[layer.Id].SelectMany(Layers)
            : [layer];
        IEnumerable<SourceLayer> Contents(string? folder) => members[folder].SelectMany(Layers)
            .Concat(folders[folder].Reverse().SelectMany(child => Contents(child.Id)));

        var legacy = Contents(null).Select(layer => layer.Id).ToList();
        var live = legacy.ToHashSet();
        var saved = (doc.StackOrder ?? []).Where(live.Contains).ToList();
        var savedIds = saved.ToHashSet();
        var following = new Dictionary<string, List<string>> { [""] = [] };
        string previous = "";
        foreach (var id in legacy)
        {
            if (savedIds.Contains(id))
                following[previous = id] = [];
            else
                following[previous].Add(id);
        }
        Order = [.. following[""], .. saved.SelectMany(id => following[id].Prepend(id))];
        Tree = Project(Order.Select(id => (SourceLayer)owners[id]).Where(layer => layer.HasPixels && !layer.IsLatent)
            .Select(layer => new Entry(layer, Ancestors(layer).Reverse().ToArray())).ToList());
    }

    private sealed record Entry(SourceLayer Layer, string[] Path)
    {
        internal string? Group => Path.FirstOrDefault();
        internal Entry Descend() => this with { Path = Path[1..] };
    }

    private List<Node> Project(List<Entry> entries)
    {
        var groups = entries.Select((entry, index) => (entry, index)).Where(item => item.entry.Group != null)
            .GroupBy(item => item.entry.Group!).ToDictionary(group => group.Key, group => group.ToList());
        var omitted = groups.Where(group => !Atomic(owners[group.Key]) &&
            group.Value[^1].index - group.Value[0].index + 1 != group.Value.Count).Select(group => group.Key).ToHashSet();
        if (omitted.Count > 0)
            return Project(entries.Select(entry => entry.Group is {} group && omitted.Contains(group) ? entry.Descend() : entry).ToList());

        var emitted = new HashSet<string>();
        var nodes = new List<Node>();
        foreach (var entry in entries)
        {
            if (entry.Group is not {} group)
                nodes.Add(new(entry.Layer, null));
            else if (emitted.Add(group))
                nodes.Add(new(owners[group], Project(groups[group].Select(item => item.entry.Descend()).ToList())));
        }
        return nodes;
    }

    private IEnumerable<string> Ancestors(object owner)
    {
        while (Parent(owner) is {} parent)
        {
            yield return parent;
            owner = owners[parent];
        }
    }

    private static string? Parent(object owner) => owner switch
    {
        SourceLayer layer => layer.ParentId ?? layer.FolderId,
        LayerFolder folder => folder.ParentFolderId,
        _ => null
    };

    private static string Id(object owner) => owner is SourceLayer layer ? layer.Id : ((LayerFolder)owner).Id;
    internal static bool Atomic(object owner) => owner switch
    {
        SourceLayer layer => layer.Kind == "group",
        LayerFolder folder => folder.IsRenderGroup || folder.Effects.Count > 0,
        _ => false
    };

    internal bool CanMove(object moving, object target) =>
        !ReferenceEquals(moving, target) && CanPosition(moving) && CanPosition(target) &&
        Ancestors(moving).FirstOrDefault(id => Atomic(owners[id])) ==
        Ancestors(target).FirstOrDefault(id => Atomic(owners[id]));

    private static bool CanPosition(object owner) => owner is SourceLayer { IsLatent: false, HasPixels: true } || Atomic(owner);

    internal List<string> Move(object moving, object target, bool inFront)
    {
        var renderOrder = Tree.SelectMany(node => node.Layers()).Select(layer => layer.Id).ToList();
        var ids = renderOrder.Where(id => BelongsTo(id, moving)).ToList();
        var remaining = renderOrder.Except(ids).ToList();
        int slot = inFront ? remaining.FindLastIndex(id => BelongsTo(id, target)) + 1
            : remaining.FindIndex(id => BelongsTo(id, target));
        remaining.InsertRange(slot, ids);
        return ReplaceSlots(Order, remaining);
    }

    private bool BelongsTo(string id, object owner) => id == Id(owner) || Atomic(owner) && Ancestors(owners[id]).Contains(Id(owner));

    internal static void ApplyRecipeOrder(Document doc, IEnumerable<string> mappedIds)
    {
        var order = new LayerStack(doc).Order;
        var ids = mappedIds.Distinct().Where(order.Contains).ToList();
        doc.StackOrder = ReplaceSlots(order, ids);
    }

    private static List<string> ReplaceSlots(List<string> order, List<string> ids)
    {
        var selected = ids.ToHashSet();
        int next = 0;
        return order.Select(id => selected.Contains(id) ? ids[next++] : id).ToList();
    }
}
