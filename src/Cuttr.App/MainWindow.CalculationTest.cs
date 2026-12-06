using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunCalculationTest()
    {
        var directory=Path.Combine(App.Artifacts, "calculation-test");Directory.CreateDirectory(directory);
        var checks=new List<string>();
        void Check(bool value,string label){if(!value)throw new InvalidOperationException(label);checks.Add(label);}
        IEnumerable<DependencyObject> Walk(DependencyObject parent)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var nested in Walk(child))yield return nested;}
        }
        TextBox Input(){UpdateLayout();return Walk(layerPromptRows).OfType<TextBox>().Single(t=>t.Tag is string);}
        async Task Edit(string text)
        {
            var input=Input();Check(input.IsEnabled && !input.IsReadOnly,"Prompt field stays editable during calculation");
            input.Text=text;
            input.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice,0,input,null){RoutedEvent=Keyboard.LostKeyboardFocusEvent});
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
        void Select(SourceLayer layer){SelectLayerRow(layer);RefreshList();UpdatePreview();RefreshInspector();}
        BezierRegion Region(SourceLayer layer,string prompt)=>new(){LayerId=layer.Id,Prompt=prompt,
            CacheKey="manual:"+layer.Fingerprint,SourceFingerprint=layer.Fingerprint,Threshold=document!.Threshold};
        try
        {
            await OpenPath(Path.Combine(App.Root,"tests","fixtures","grouped.psd"));
            liveNodePreview.IsChecked=false;
            collapsedGroups.Clear();RefreshList();
            var layers=document!.Layers.Where(l=>l.HasPixels && l.Kind!="group").Take(2).ToArray();
            var first=layers[0];var second=layers[1];
            if(!layerPromptsOpen)ToggleLayerPrompts();
            Select(first);CreateLayerPromptNode();await Edit("eyes");
            var pending=new TaskCompletionSource<Document>();Document? sent=null;int requests=0;
            CalculationRequestOverride=(_,request,_)=>{requests++;sent=request;return pending.Task;};
            var calculation=CreateLayerRegions();
            Check(busy && !InteractionBlocked && layerList.IsEnabled && imageCanvas.IsEnabled && graph.IsEnabled && modeButtons.Values.All(b=>b.IsEnabled),"SAM calculation leaves navigation and canvases enabled");
            Check(!saveButton.IsEnabled && !exportButton.IsEnabled && toolbarCancelButton.IsEnabled,"Worker actions remain serialized and cancellation available");
            SetMode("Nodes");Select(second);CreateLayerPromptNode();await Edit("missing hand\nmissing foot");
            Check(LayerPromptLists(second).Single().Prompts.Length==2,"Disconnected layer can acquire and edit its own prompt list during SAM");
            Check(sent!.PromptLists.Count==1 && sent.Connections.All(c=>c.LayerId!=second.Id),"Calculation uses an isolated request snapshot");
            await CreateLayerRegions();Check(requests==1,"A second calculation does not overlap the running request");
            var other=Region(second,"missing hand");document.SourceRegions.Add(other);
            var otherPart=Region(second,"missing foot");document.PartRegions.Add(otherPart);
            var generated=Region(first,"eyes");
            var draft=Input();draft.Text="unfinished next prompt";
            pending.SetResult(new(){SourceRegions=[generated],PartRegions=[Region(first,"eyes")]});await calculation;
            Check(mode=="Nodes" && selectedLayerId==second.Id && ReferenceEquals(Input(),draft) && draft.Text=="unfinished next prompt","Completion preserves current layer, mode and uncommitted typing");
            Check(document.SourceRegions.Contains(other) && document.PartRegions.Contains(otherPart) && document.SourceRegions.Contains(generated),"Region results merge only the requested source");
            await Edit("missing hand\nmissing foot");
            Select(first);pending=new();calculation=CreateLayerRegions();await Edit("new eyes");
            var stale=Region(first,"eyes");pending.SetResult(new(){SourceRegions=[stale]});await calculation;
            Check(!document.SourceRegions.Contains(stale) && LayerPromptLists(first).Single().Text=="new eyes","Late region result cannot overwrite edits to its own prompts");

            // A shared list invalidates every connected layer, not only the selected one.
            var shared=LayerPromptLists(first).Single();document.Connections.Add(new(){LayerId=second.Id,PromptListId=shared.Id});
            var before=Json.Decode<Document>(Json.Encode(document));shared.Text="shared edit";
            Check(CalculationKey(before,first.Id)!=CalculationKey(document,first.Id) && CalculationKey(before,second.Id)!=CalculationKey(document,second.Id),"Shared prompt edits invalidate all connected source results");
            document.Connections.RemoveAll(c=>c.LayerId==second.Id && c.PromptListId==shared.Id);

            pending=new();calculation=ProcessDocument();
            var output=Json.Decode<Document>(Json.Encode(sent));output.Metrics=new();
            output.Results=[new(){Id="first",LayerId=first.Id,Prompt="shared edit",Status="No mask"},new(){Id="second",LayerId=second.Id,Prompt="old",Status="No mask"}];
            output.OutputBuilds[first.Id]=new(){Hash="first-build"};output.OutputBuilds[second.Id]=new(){Hash="second-build"};
            SetMode("Source");Select(second);await Edit("new hand");
            pending.SetResult(output);await calculation;
            Check(mode=="Source" && selectedLayerId==second.Id && LayerPromptLists(second).Single().Text=="new hand","Output completion preserves navigation and concurrent prompt edits");
            Check(document.Results.Any(c=>c.Id=="first") && document.Results.All(c=>c.Id!="second") && document.OutputStale && document.OutputBuilds.ContainsKey(first.Id),"Output commits unchanged sources and leaves edited sources stale for the next build");
            Undo();Check(document!.PromptLists.Single(p=>p.Id==LayerPromptLists(second).Single().Id).Text=="missing hand\nmissing foot","Concurrent prompt edits retain undo history");
            Redo();second=document!.Layers.Single(l=>l.Id==second.Id);first=document.Layers.Single(l=>l.Id==first.Id);Select(first);

            var cancelPending=new TaskCompletionSource<Document>();
            CalculationRequestOverride=(_,_,token)=>cancelPending.Task.WaitAsync(token);
            var original=Json.Encode(document);calculation=CreateLayerRegions();CancelOperation();await calculation;
            Check(!busy && !InteractionBlocked && saveButton.IsEnabled && Json.Encode(document)==original,"Cancellation restores controls and preserves project data");
            CalculationRequestOverride=(_,_,_)=>Task.FromException<Document>(new InvalidOperationException("Expected test failure"));
            try{await CreateLayerRegions();}catch(InvalidOperationException error)when(error.Message=="Expected test failure"){}
            Check(!busy && !InteractionBlocked && saveButton.IsEnabled,"Worker failure restores editable state");
            var exclusive=new TaskCompletionSource();var saving=RunBusy("Test exclusive operation",_=>exclusive.Task);
            Check(InteractionBlocked && !layerList.IsEnabled && !graph.IsEnabled,"Exclusive operations still lock editing");
            exclusive.SetResult();await saving;
            var operations=new List<string>();
            var newRegion=Region(first,"recalculated");
            CalculationRequestOverride=(operation,request,_)=>
            {
                operations.Add(operation);
                var result=Json.Decode<Document>(Json.Encode(request));result.Metrics=new();
                if(operation=="create_editable_regions")result.SourceRegions.Add(newRegion);
                if(operation=="rebuild_outputs" && operations.Count>1)
                    Check(request.SourceRegions.Any(r=>r.Id==newRegion.Id) && document!.SourceRegions.All(r=>r.Id!=newRegion.Id),
                        "Recalculate all passes new curves to output before publishing either stage");
                return Task.FromResult(result);
            };
            await RecalculateOutputLayers();
            Check(operations.SequenceEqual(new[]{"rebuild_outputs"}),"Output recalculation only requests conversion of saved curves");
            operations.Clear();
            await ProcessDocument(forceRebuildOutputLayers:true,recalculateRegions:true);
            Check(operations.SequenceEqual(new[]{"create_editable_regions","rebuild_outputs"}) && document!.SourceRegions.Any(r=>r.Id==newRegion.Id),
                "Recalculate all runs region acquisition before output conversion");
            var beforeCancel=Json.Encode(document);operations.Clear();
            CalculationRequestOverride=(operation,request,token)=>
            {
                operations.Add(operation);
                cancellation!.Cancel();
                return Task.FromResult(request);
            };
            await ProcessDocument(forceRebuildOutputLayers:true,recalculateRegions:true);
            Check(operations.SequenceEqual(new[]{"create_editable_regions"}) && Json.Encode(document)==beforeCancel,
                "Cancelling all after region calculation skips output and preserves the document");
            File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="passed",checks}));
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally{CalculationRequestOverride=null;dirty=false;closingApproved=true;Close();}
    }
}
