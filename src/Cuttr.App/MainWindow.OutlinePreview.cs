using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Security.Cryptography;
using System.Text;

namespace Cuttr.App;

public partial class MainWindow
{
    private readonly CheckBox outlinedPreview = L.With(new global::System.Windows.Controls.CheckBox(){ IsChecked=true }, "Content", L.Get("CybSuF"));
    private Dictionary<string,CutLayer> outlinedCuts = [];
    private string? outlinedKey, failedOutlineKey;
    private bool ShowingOutlined => mode=="Output" && outlinedPreview.IsChecked==true;
    private OutlineDependencyState? lastOutlineDependencies;
    private string? lastOutlineDependencyKey;
    private sealed record OutlineDependencyState(double Outline, double Feather,
        (string?,string,string,double,double)[] Adjustments,
        (string,string,int,int,int,int)[] Sources, (string,string?,string?,string,string?)[] Cuts);
    private string? CurrentOutlineKey()
    {
        if(document is not {HasProcessed:true,OutputStale:false} || !MaskFieldsValid)return null;
        var state = new OutlineDependencyState(document.MaskOutline,document.MaskFeather,
            document.MaskAdjustments.Select(s=>(s.CutId,s.LayerId,s.Prompt,s.MaskOutline,s.MaskFeather)).ToArray(),
            document.Layers.Select(l=>(l.Id,l.Image,l.Left,l.Top,l.Width,l.Height)).ToArray(),
            document.Outputs.Select(c=>(c.Id,c.Mask,c.Image,c.LayerId,c.OutlineData?.Hash)).ToArray());
        if(lastOutlineDependencies is {} old && old.Outline==state.Outline && old.Feather==state.Feather &&
            old.Adjustments.SequenceEqual(state.Adjustments) && old.Sources.SequenceEqual(state.Sources) && old.Cuts.SequenceEqual(state.Cuts))
            return lastOutlineDependencyKey;
        lastOutlineDependencies=state;
        return lastOutlineDependencyKey=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Json.Encode(new {
            document.MaskOutline,document.MaskFeather,document.MaskAdjustments,
            sources=document.Layers.Select(l=>new{l.Id,l.Image,l.Left,l.Top,l.Width,l.Height}),
            cuts=document.Outputs.Select(c=>new{c.Id,c.Mask,c.Image,c.LayerId,outlineHash=c.OutlineData?.Hash})
        }))));
    }
    private bool OutlinePreviewReady => outlinedKey!=null && outlinedKey==CurrentOutlineKey();
    private CutLayer? DisplayCut(CutLayer cut) => !ShowingOutlined ? cut
        : outlinedCuts.GetValueOrDefault(cut.Id) is {} display && display.OutlineData?.BaseImage==cut.Image ? display : null;

    private async Task EnsureOutput()
    {
        if(mode!="Output" || busy || document==null || !MaskFieldsValid)return;
        failedOutlineKey=null;
        if(!document.HasProcessed || document.OutputStale ||
            document.Layers.Any(l=>l.Cut && l.HasPixels && !document.OutputBuilds.ContainsKey(l.Id)))
            await ProcessDocument();
        else
            await RefreshOutlinePreview();
        await imageCanvas.WaitForImagesAsync();
    }

    private async void CommitOutputOnCanvas(object sender,MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=MouseButton.Left || mode!="Output" || busy || !MaskFieldsValid)return;
        // Consume the commit click so rebuilding cannot start a canvas drag.
        if(document!=null && (!document.HasProcessed || document.OutputStale || !OutlinePreviewReady))
        {e.Handled=true;Keyboard.ClearFocus();await EnsureOutput();}
    }

    private void InitializeOutlinePreview()
    {
        Identify(outlinedPreview,L.Get("CybSuF"));
        L.Set(outlinedPreview, "ToolTip", L.Get("DLrwfH"));
        outlinedPreview.Click+=(_,_)=>
        {
            failedOutlineKey=null;
            if(outlinedPreview.IsChecked==true && mode!="Output")SetMode("Output");
            RefreshList();RefreshInspector();UpdatePreview();QueueOutlinePreview();
        };
        imageCanvas.PreviewMouseDown+=CommitOutputOnCanvas;
    }

    private void QueueOutlinePreview()
    {
        outlinedPreview.IsEnabled=!busy && document?.HasProcessed==true;
        var key=CurrentOutlineKey();
        var previous=outlinedKey;
        if(key!=null && key!=outlinedKey)UsePreparedOutlines(key);
        if(ShowingOutlined && previous!=outlinedKey)UpdatePreview();
    }

    private void UsePreparedOutlines(string key)
    {
        if(document==null)return;
        var prepared=new Dictionary<string,CutLayer>();
        foreach(var cut in document.Outputs)
        {
            var source=document.Layers.FirstOrDefault(l=>l.Id==cut.LayerId);
            var settings=document.MaskAdjustments.Where(s=>s.LayerId==cut.LayerId && s.Prompt.Equals(cut.Prompt,StringComparison.OrdinalIgnoreCase)).ToList();
            var setting=settings.FirstOrDefault(s=>s.CutId==cut.Id) ?? settings.FirstOrDefault(s=>s.CutId==null);
            double outline=cut.IsUnlabeled?0:setting?.MaskOutline??document.MaskOutline;
            double feather=cut.IsUnlabeled?0:setting?.MaskFeather??document.MaskFeather;
            if(cut.OutlineData is not {} data || source==null || data.BaseImage!=cut.Image || data.BaseMask!=cut.Mask ||
                data.SourceImage!=source.Image || data.SourceLeft!=source.Left || data.SourceTop!=source.Top ||
                data.Outline!=outline || data.Feather!=feather ||
                !System.IO.File.Exists(worker.Asset(data.Image)) || !System.IO.File.Exists(worker.Asset(data.Mask)))return;
            var display=cut.DisplayCopy();
            display.Image=data.Image;display.Mask=data.Mask;display.Left=data.Left;display.Top=data.Top;
            display.Width=data.Width;display.Height=data.Height;prepared.Add(cut.Id,display);
        }
        outlinedCuts=prepared;outlinedKey=key;failedOutlineKey=null;
    }

    private async Task RefreshOutlinePreview()
    {
        var key=CurrentOutlineKey();
        if(busy || document==null || key==null || key==outlinedKey || key==failedOutlineKey)return;
        // Retry errors or cancellations only on the next canvas click or entry
        // into Output; UI refreshes keep the last successful build intact.
        failedOutlineKey=key;
        var request=Json.Decode<Document>(Json.Encode(document));
        await RunBusy(L.Get("BMv7Nx"),async token=>
        {
            var preview=await worker.Send<Document>("outline_preview",request,token:token);
            if(key!=CurrentOutlineKey())return;
            var prepared=preview.Results.ToDictionary(c=>c.Id);
            foreach(var cut in document.Results.Concat(document.Outputs))
                if(prepared.TryGetValue(cut.Id,out var ready))cut.OutlineData=ready.OutlineData;
            outlinedCuts=preview.Outputs.ToDictionary(c=>c.Id);
            outlinedKey=CurrentOutlineKey();failedOutlineKey=null;
            dirty=true;snapshot=CaptureSnapshot();
            layerThumbnails.Clear();RefreshList();UpdatePreview();
            L.Set(status, "Text", L.Get("CIZCaF"));
        });
        UpdatePreview();
    }
}
