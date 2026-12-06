using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    private readonly CheckBox liveNodePreview=L.With(new global::System.Windows.Controls.CheckBox(){IsChecked=true,Margin=new(10,0,10,0)}, "Content", L.Get("DD1469"));
    private readonly DispatcherTimer nodePreviewTimer=new(){Interval=TimeSpan.FromMilliseconds(650)};
    private readonly StackPanel nodePreviewPanel=new(){Margin=new(0,12,0,0)};
    private readonly Dictionary<string,PromptPreview> nodePreviewResults=[];
    private readonly Dictionary<string,System.Windows.Media.ImageSource> nodePreviewBitmaps=[];
    private readonly Dictionary<string,string> nodePreviewMessages=[];
    private string? nodePreviewKey;
    private bool nodePreviewRunning,nodePreviewClosed;
    private long nodePreviewRevision;
    internal Func<Document,string,string,Task<PromptPreview>>? NodePreviewRequestOverride;

    private void InitializeNodePreview()
    {
        Identify(liveNodePreview,L.Get("DD1469"));nodeActions.Children.Add(liveNodePreview);
        L.Set(liveNodePreview, "ToolTip", L.Get("ABb70v"));
        liveNodePreview.Click+=(_,_)=>QueueNodePreview();
        graph.PreviewSelectionChanged+=QueueNodePreview;
        nodePreviewTimer.Tick+=async(_,_)=>await RefreshNodePreview();
        Closed+=(_,_)=>{nodePreviewClosed=true;nodePreviewRevision++;nodePreviewTimer.Stop();};
    }

    private List<SourceLayer> NodePreviewSources()
    {
        if(document==null)return [];
        var ids=document.Connections.Where(c=>c.PromptListId==graph.SelectedNode).Select(c=>c.LayerId).ToHashSet();
        return document.Layers.Where(l=>ids.Contains(l.Id) && l.Cut && l.HasPixels).ToList();
    }

    private string? CurrentNodePreviewKey()
    {
        if(nodePreviewClosed || busy || document==null || mode!="Nodes" || liveNodePreview.IsChecked!=true)return null;
        var node=document.PromptLists.FirstOrDefault(n=>n.Id==graph.SelectedNode);
        var prompt=graph.PreviewPrompt;
        if(node==null || string.IsNullOrWhiteSpace(prompt) || !node.Prompts.Contains(prompt,StringComparer.OrdinalIgnoreCase))return null;
        var sources=NodePreviewSources();if(sources.Count==0)return null;
        return Json.Encode(new{node.Id,prompt,document.Threshold,sources=sources.Select(l=>new{l.Id,l.Fingerprint,l.Image,l.Left,l.Top})});
    }

    private void QueueNodePreview()
    {
        var key=CurrentNodePreviewKey();
        if(key==nodePreviewKey)return;
        nodePreviewRevision++;nodePreviewKey=key;nodePreviewTimer.Stop();
        nodePreviewResults.Clear();nodePreviewBitmaps.Clear();nodePreviewMessages.Clear();graph.ClearPreviewStatuses();
        if(key!=null)
        {
            foreach(var source in NodePreviewSources())
            {nodePreviewMessages[source.Id]=L.Get("DbOAIk");graph.SetPreviewStatus(source.Id,L.Get("CxCi4G"));}
            if(!nodePreviewRunning)nodePreviewTimer.Start();
        }
        RenderNodePreview();
    }

    private void RenderNodePreview()
    {
        nodePreviewPanel.Children.Clear();
        if(mode!="Nodes" || document==null)return;
        nodePreviewPanel.Children.Add(Text(L.Get("DdjbNg"),14,"AccentBrush"));
        nodePreviewPanel.Children.Add(Text(liveNodePreview.IsChecked!=true?L.Get("ABG628"):
            nodePreviewKey==null?L.Get("BaSzad"):
            L.Format("DormEm", graph.PreviewPrompt),11,"MutedBrush"));
        foreach(var source in NodePreviewSources())
        {
            var title=Text(source.Name,12);title.Margin=new(0,10,0,3);nodePreviewPanel.Children.Add(title);
            if(nodePreviewResults.TryGetValue(source.Id,out var result))
            {
                nodePreviewPanel.Children.Add(new Image{Source=nodePreviewBitmaps.GetValueOrDefault(source.Id),MaxHeight=155,HorizontalAlignment=HorizontalAlignment.Left});
                nodePreviewPanel.Children.Add(Text(result.Found?L.Format("CzJc36", result.Confidence) : L.Get("DcZHiY"),11,result.Found?"AccentBrush":"MutedBrush"));
            }
            else if(nodePreviewMessages.TryGetValue(source.Id,out var message))nodePreviewPanel.Children.Add(Text(message,11,"MutedBrush"));
        }
    }

    private async Task RefreshNodePreview()
    {
        nodePreviewTimer.Stop();
        var key=nodePreviewKey;var revision=nodePreviewRevision;
        if(nodePreviewRunning || key==null || key!=CurrentNodePreviewKey() || document==null)return;
        nodePreviewRunning=true;
        var request=Json.Decode<Document>(Json.Encode(document));
        var prompt=graph.PreviewPrompt!;var sources=NodePreviewSources();
        try
        {
            foreach(var source in sources)
            {
                if(revision!=nodePreviewRevision || key!=CurrentNodePreviewKey())break;
                nodePreviewMessages[source.Id]=L.Get("CPjKRS");
                graph.SetPreviewStatus(source.Id,L.Get("DZGY3u"));RenderNodePreview();
                try
                {
                    // One request at a time shares the main worker/model. Edits
                    // replace the pending generation; they never kill inference.
                    var result=NodePreviewRequestOverride is {} send
                        ? await send(request,source.Id,prompt)
                        : await worker.Send<PromptPreview>("prompt_preview",request,
                            options:new{layerId=source.Id,prompt},reportProgress:false);
                    if(revision!=nodePreviewRevision || key!=CurrentNodePreviewKey())break;
                    var pixels=await ImageAssetCache.GetAsync(worker.Asset(result.Image));
                    if(revision!=nodePreviewRevision || key!=CurrentNodePreviewKey())return;
                    nodePreviewBitmaps[source.Id]=pixels;
                    nodePreviewResults[source.Id]=result;
                    graph.SetPreviewStatus(source.Id,result.Found?L.Format("DvkRQy", prompt, result.Confidence):L.Format("BIbKs6", prompt));
                }
                catch(Exception error)
                {
                    if(revision!=nodePreviewRevision || key!=CurrentNodePreviewKey())break;
                    nodePreviewMessages[source.Id]=L.Concat(L.Get("CsRpix"),error.Message);
                    graph.SetPreviewStatus(source.Id,L.Get("ADoLvo"));
                }
                RenderNodePreview();
            }
        }
        finally
        {
            nodePreviewRunning=false;
            if(!nodePreviewClosed && nodePreviewKey!=null && revision!=nodePreviewRevision && nodePreviewKey==CurrentNodePreviewKey())nodePreviewTimer.Start();
        }
    }
}
