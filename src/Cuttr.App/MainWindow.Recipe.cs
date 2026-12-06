using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Cuttr.App;

public partial class MainWindow
{
    private const string RecipeFilter="Cuttr layer recipe (*.cuttr-recipe.json)|*.cuttr-recipe.json";
    private Window? recipeWindow;
    private Button? recipeButton, recipeExport, recipeApply, recipeDraftTab, recipeProjectTab, recipeCopy;
    private Button? draftDivide, draftFace, draftEffects, draftEdit, draftRemove, draftUndo;
    private FrameworkElement? draftTools, recipeRecovery;
    private TextBlock? recipeDetails;
    private Controls.RecipeGraph? recipeGraph;
    private LayerRecipe? draftRecipe;
    private string? draftName;
    private bool viewingDraft, draftDirty;
    private RecipeTarget draftRoot=NewDraftRoot();
    private readonly Stack<List<RecipeStep>> draftHistory=new();
    private List<RecipeStep>? displayedRecipe;
    private int displayedRecipeCount=-1;
    private static RecipeTarget NewDraftRoot()=>new(Guid.NewGuid().ToString("N"),L.Get("ArRoot"),"layer");

    private static RecipeTarget RecipeReference(Document doc,object owner)=>owner switch
    {
        SourceLayer l=>new(l.Id,l.Name,l.Kind=="group"?"group":"layer"),
        LayerFolder f=>new(f.Id,f.Name,"folder"),
        ReconstructionAttachment p=>PatchReference(doc.Layers.First(l=>l.Reconstructions.Contains(p)),p),
        _=>throw new ArgumentException("Unknown recipe target.")
    };
    private static RecipeTarget PatchReference(SourceLayer layer,ReconstructionAttachment patch)=>
        new(patch.Id,$"{layer.Name} / Reconstruction {layer.Reconstructions.IndexOf(patch)+1}","reconstruction",OwnerId:layer.Id);

    private void RecordReconstructionSettings(SourceLayer owner,ReconstructionAttachment patch,LayerEffect fx)
    {
        if(document==null)return;
        var steps=document.RecipeSteps ??= [];
        var effect=LayerRecipe.Parameters(fx);
        var previous=steps.LastOrDefault(s=>s.Target.Id==patch.Id && s.Effect?.Id==fx.Id);
        if(previous?.Effect!=null && Json.Encode(previous.Effect)==Json.Encode(effect))return;
        var step=new RecipeStep { Operation=previous==null?"add":"edit",Target=PatchReference(owner,patch),
            Effect=effect,Index=patch.Effects.IndexOf(fx) };
        if(previous?.Operation=="edit" && steps[^1]==previous && editGroup=="fx:"+fx.Id &&
            Environment.TickCount64-lastGroupedEdit<750){steps[^1]=step;displayedRecipeCount=-1;}
        else steps.Add(step);
    }

    internal static string RecipeOperation(RecipeStep s)=>s.Operation switch
    {
        "divideModel"=>L.Get("MpCmd1"), "faceExtract"=>L.Get("AxFace"), "eyeDivision"=>L.Get("AyeDiv"),
        "divide" or "split"=>L.Get("AjJyT9"), "mergeIslands" or "mergeDown"=>L.Get("BFJGvc"),
        "extract"=>L.Get("RxExtr"), "workingCopy"=>L.Get("ArWork"), "add"=>L.Get("CAlid6"), "edit"=>L.Get("AtuG9X"),
        "move"=>L.Get("CV9CHB"), "remove"=>L.Get("D4ouN7"), _=>s.Operation
    };

    private void ToggleRecipe()
    {
        if(recipeWindow!=null){recipeWindow.Close();return;}
        var window=new Window {Owner=Shell,Width=Math.Min(880,SystemParameters.WorkArea.Width),Height=Math.Min(540,SystemParameters.WorkArea.Height),
            MinWidth=420,MinHeight=300,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        LicenseWindowParts.ApplyTheme(window);recipeWindow=window;
        var layout=new DockPanel();
        var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);layout.Children.Add(top);
        var tabs=new WrapPanel{Background=B("PanelBrush")};top.Children.Add(tabs);
        recipeProjectTab=Button(L.Get("B4rm3i"),()=>ShowRecipeMode(false));
        recipeDraftTab=Button(L.Get("ArDrft"),()=>ShowRecipeMode(true));
        tabs.Children.Add(recipeProjectTab);tabs.Children.Add(recipeDraftTab);
        var files=new WrapPanel{Margin=new(0,1,0,1),Background=B("PanelBrush")};top.Children.Add(files);
        files.Children.Add(Button(L.Get("ArNewR"),()=>StartRecipeDraft(false)));
        files.Children.Add(Button(L.Get("BpYBXx"),OpenRecipe));
        recipeExport=Button(L.Get("DNE0uq"),ExportRecipe);files.Children.Add(recipeExport);
        recipeCopy=Button(L.Get("ArCopy"),()=>StartRecipeDraft(true));files.Children.Add(recipeCopy);
        recipeApply=Button(L.Get("D9l7Jj"),()=>_=ApplyDraftRecipe());files.Children.Add(recipeApply);
        files.Children.Add(LayerIcon("minus",L.Get("DWzKzw"),()=>recipeGraph?.ZoomBy(1/1.2)));
        files.Children.Add(LayerIcon("plus",L.Get("D0G5Fa"),()=>recipeGraph?.ZoomBy(1.2)));
        files.Children.Add(LayerIcon("fitView",L.Get("ArFitG"),()=>recipeGraph?.Fit()));
        recipeRecovery=HelpIcon(L.Get("BRW0Zu"));files.Children.Add(recipeRecovery);
        var tools=new WrapPanel{Background=B("PanelBrush")};draftTools=tools;top.Children.Add(tools);
        draftDivide=Button(L.Get("AjJyT9"),()=>EditDraftDivision(null));tools.Children.Add(draftDivide);
        draftFace=Button(L.Get("AxFace"),AddDraftFacePreset);tools.Children.Add(draftFace);
        draftEffects=Button(L.Get("CAlid6"),()=>{});tools.Children.Add(draftEffects);
        var menu=new ContextMenu();
        foreach(string kind in PixelEffects)
        {
            var item=new MenuItem{Header=EffectTitle(kind)};
            item.Click+=(_,_)=>EditDraftEffect(kind,null);menu.Items.Add(item);
        }
        draftEffects.Click+=(_,_)=>{menu.PlacementTarget=draftEffects;menu.IsOpen=true;};
        draftEdit=Button(L.Get("ArEdit"),EditDraftStep);tools.Children.Add(draftEdit);
        draftRemove=Button(L.Get("ArDrop"),RemoveDraftStep);tools.Children.Add(draftRemove);
        draftUndo=LayerIcon("undo",L.Get("ArUndo"),UndoDraft);tools.Children.Add(draftUndo);
        recipeDetails=Text("",12);
        var details=new ScrollViewer{Content=recipeDetails,MaxHeight=112,Padding=new(12,7,12,7),
            Background=B("PanelBrush"),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        DockPanel.SetDock(details,Dock.Bottom);layout.Children.Add(details);
        recipeGraph=new();recipeGraph.SelectionChanged+=RefreshRecipeSelection;
        layout.Children.Add(recipeGraph);window.Content=layout;
        window.Closed+=(_,_)=>{recipeWindow=null;recipeGraph=null;displayedRecipe=null;displayedRecipeCount=-1;};
        RefreshRecipe();window.Show();
    }

    private void ShowRecipeMode(bool draft)
    {
        viewingDraft=draft;
        if(draft && draftRecipe==null)draftRecipe=new("cuttr-layer-recipe",1,[]);
        displayedRecipeCount=-1;RefreshRecipe();
    }

    private void RefreshRecipe()
    {
        if(recipeButton!=null)recipeButton.IsEnabled=!InteractionBlocked;
        if(recipeWindow==null || recipeGraph==null)return;
        var steps=viewingDraft?draftRecipe?.Steps:document?.RecipeSteps;
        recipeProjectTab!.SetResourceReference(BackgroundProperty,viewingDraft?"PanelBrush":"HoverBrush");
        recipeDraftTab!.SetResourceReference(BackgroundProperty,viewingDraft?"HoverBrush":"PanelBrush");
        recipeCopy!.Visibility=viewingDraft?Visibility.Collapsed:Visibility.Visible;recipeCopy.IsEnabled=steps?.Count>0;
        recipeApply!.Visibility=draftTools!.Visibility=viewingDraft?Visibility.Visible:Visibility.Collapsed;
        recipeExport!.IsEnabled=steps?.Count>0 && !busy;
        recipeApply.IsEnabled=steps?.Count>0 && EditingLayers && !busy && mode=="Source";
        recipeRecovery!.Visibility=steps?.Any(s=>s.Recovered)==true?Visibility.Visible:Visibility.Collapsed;
        recipeWindow.IsEnabled=!busy;
        L.Set(recipeWindow,"Title",viewingDraft?L.Concat(L.Get("Cj6kFg")," — ",draftName??L.Get("ArDrft"),draftDirty?" *":""):L.Get("Cj6kFg"));
        if(steps==displayedRecipe && displayedRecipeCount==(steps?.Count??0))return;
        displayedRecipe=steps;displayedRecipeCount=steps?.Count??0;
        recipeGraph.Bind(steps??[],viewingDraft?draftRoot:null,recipeGraph.Target?.Id,recipeGraph.Step);
    }

    private void RefreshRecipeSelection()
    {
        var target=recipeGraph?.Target;
        var step=recipeGraph?.Step;
        draftDivide!.IsEnabled=target?.Kind=="layer";
        draftFace!.IsEnabled=target?.Kind=="layer";
        draftEffects!.IsEnabled=target!=null;
        draftEdit!.IsEnabled=step is {Operation:"divide",Outputs.Count:2} or {Operation:"add" or "edit",Effect:not null};
        draftRemove!.IsEnabled=step!=null;draftUndo!.IsEnabled=draftHistory.Count>0;
        string details=target?.Name??"";
        if(step!=null)
        {
            details=RecipeOperation(step)+" · "+step.Target.Name;
            if(step.Effect is {} effect)
                details+=" · "+EffectTitle(effect.Kind)+" · "+(effect.Visible?L.Get("ClJo3R"):L.Get("CNOpG0"))+
                    " · "+L.Format("AXvpJA",step.Index+1)+string.Concat(effect.Settings.Select(kv=>"\n"+kv.Key+"  "+kv.Value));
            else details+=" → "+string.Join(" + ",step.Outputs.Select(o=>o.Name));
            if(step.Operation=="faceExtract")details+="\n"+step.SkinPrompt;
            if(step.Operation=="divide")details+="\n"+L.Format("B9pOhT",step.IslandAreaPercent,step.MinLoopArea,
                step.SplitRemainder?L.Get("AXW0YX"):L.Get("CWAo9b"));
        }
        recipeDetails!.Text=details;
    }

    private void OpenRecipe()
    {
        var file=new OpenFileDialog{Title=L.Get("BpYBXx"),Filter=RecipeFilter};
        if(file.ShowDialog(recipeWindow)!=true)return;
        try { var loaded=LayerRecipe.Read(file.FileName);if(CanReplaceDraft())SetDraft(loaded,Path.GetFileName(file.FileName),false); }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException){ShowError(ex.Message);}
    }

    private void ExportRecipe()
    {
        var recipe=viewingDraft?draftRecipe:document==null?null:LayerRecipe.From(document);
        if(recipe?.Steps is not {Count:>0})return;
        var file=new SaveFileDialog {Title=L.Get("DNE0uq"),Filter=RecipeFilter,DefaultExt=".cuttr-recipe.json",
            FileName=viewingDraft?draftName??"Recipe.cuttr-recipe.json":string.Concat(document!.Name.Split(Path.GetInvalidFileNameChars()))+".cuttr-recipe.json"};
        if(file.ShowDialog(recipeWindow)!=true)return;
        try
        {
            recipe.Write(file.FileName);
            if(viewingDraft){draftDirty=false;draftName=Path.GetFileName(file.FileName);RefreshRecipe();}
            L.Set(status,"Text",L.Format("BB7PD8",Path.GetFileName(file.FileName)));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){ShowError(ex.Message);}
    }
}
