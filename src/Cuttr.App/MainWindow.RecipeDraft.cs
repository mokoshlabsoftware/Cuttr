using System.Windows;
using System.Windows.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    private bool CanReplaceDraft()=>!draftDirty || MessageBox.Show(recipeWindow!,L.Get("ArLose"),L.Get("ArDrft"),
        MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;

    private void StartRecipeDraft(bool copyProject)
    {
        if(!CanReplaceDraft())return;
        var recipe=copyProject && document!=null
            ? Json.Decode<LayerRecipe>(Json.Encode(LayerRecipe.From(document))) : new("cuttr-layer-recipe",1,[]);
        SetDraft(recipe,null,recipe.Steps.Count>0);
    }

    private void SetDraft(LayerRecipe recipe,string? name,bool changed)
    {
        draftRecipe=recipe;draftName=name;draftDirty=changed;draftHistory.Clear();
        draftRoot=recipe.Steps.FirstOrDefault()?.Target??NewDraftRoot();
        ShowRecipeMode(true);
    }

    private void RememberDraft()
    {
        draftHistory.Push(Json.Decode<List<RecipeStep>>(Json.Encode(draftRecipe!.Steps)));
        draftDirty=true;displayedRecipeCount=-1;
    }

    private void UndoDraft()
    {
        if(!viewingDraft || draftRecipe==null || !draftHistory.TryPop(out var previous))return;
        draftRecipe=draftRecipe with {Steps=previous};draftDirty=true;displayedRecipeCount=-1;RefreshRecipe();
    }

    private void EditDraftStep()
    {
        if(recipeGraph?.Step is not {} step)return;
        if(step.Operation=="divide")EditDraftDivision(step);
        else if(step.Effect!=null)EditDraftEffect(step.Effect.Kind,step);
    }

    private void EditDraftDivision(RecipeStep? step)
    {
        if(!viewingDraft || recipeGraph?.Target is not {Kind:"layer"} target || draftRecipe==null)return;
        var dialog=new Window {Owner=recipeWindow,Width=355,Title=L.Get("AjJyT9")+" · "+target.Name,
            SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize};
        LicenseWindowParts.ApplyTheme(dialog);
        var panel=new StackPanel{Margin=new(14)};
        TextBox NameField(string caption,string? value)
        {
            panel.Children.Add(Text(caption,12));
            var field=new TextBox{Text=value??"",Margin=new(0,4,0,9)};
            Identify(field,caption);panel.Children.Add(field);return field;
        }
        var first=NameField(L.Get("DvFrst"),step?.FirstName);
        var rest=NameField(L.Get("DvRest"),step?.RemainderName??L.Get("ArRest"));
        var save=Button(L.Get("AjJyT9"),()=>dialog.DialogResult=true);save.IsDefault=true;
        void Validate()=>save.IsEnabled=first.Text.Trim().Length>0 && rest.Text.Trim().Length>0 &&
            !first.Text.Trim().Equals(rest.Text.Trim(),StringComparison.OrdinalIgnoreCase);
        first.TextChanged+=(_,_)=>Validate();rest.TextChanged+=(_,_)=>Validate();Validate();
        panel.Children.Add(save);dialog.Content=panel;dialog.Loaded+=(_,_)=>first.Focus();
        if(dialog.ShowDialog()==true)SaveDraftDivision(target,step,first.Text.Trim(),rest.Text.Trim());
    }

    private RecipeStep SaveDraftDivision(RecipeTarget target,RecipeStep? step,string first,string rest)
    {
        RememberDraft();
        if(step==null)
        {
            step=new RecipeStep{Operation="divide",SplitRemainder=true,Target=target,BranchId=Guid.NewGuid().ToString("N"),
                Outputs=[new(Guid.NewGuid().ToString("N"),first,"layer"),new(Guid.NewGuid().ToString("N"),rest,"layer")],
                AlphaMagnetPx=CommonSettings.Current.AlphaMagnetPx,OutlineExpansionPx=CommonSettings.Current.OutlineExpansionPx,
                FillDefaults=CommonSettings.Current.FillDefaults,
                IslandAreaPercent=Preferences.Current.IslandAreaPercent,MinLoopArea=Preferences.Current.MinimumLoopArea};
            draftRecipe!.Steps.Add(step);
        }
        else
        {
            var names=new Dictionary<string,string>{{step.Outputs[0].Id,first},{step.Outputs[1].Id,rest}};
            RecipeTarget Rename(RecipeTarget t)=>names.TryGetValue(t.Id,out var name)?t with{Name=name}:t;
            foreach(var s in draftRecipe!.Steps)
            {
                s.Target=Rename(s.Target);s.Inputs=s.Inputs.Select(Rename).ToList();s.Outputs=s.Outputs.Select(Rename).ToList();
            }
        }
        step.FirstName=first;step.RemainderName=rest;
        RefreshRecipe();recipeGraph!.SelectTarget(target.Id,step);
        return step;
    }

    private void EditDraftEffect(string kind,RecipeStep? step)
    {
        if(!viewingDraft || recipeGraph?.Target is not {} target || draftRecipe==null)return;
        var effect=step?.Effect is {} old?LayerRecipe.Parameters(old):new LayerEffect{Kind=kind};
        var editor=new LayerEffectWindow(effect,null){Owner=recipeWindow};
        if(editor.ShowDialog()==true)SaveDraftEffect(target,step,effect);
    }

    private void SaveDraftEffect(RecipeTarget target,RecipeStep? step,LayerEffect effect)
    {
        var steps=draftRecipe!.Steps;
        if(step==null)
        {
            int count=steps.Where(s=>s.Target.Id==target.Id).Sum(s=>s.Operation switch{"add"=>1,"remove"=>-1,_=>0});
            if(count>=64){ShowError("This effect stack already has 64 effects.");return;}
            RememberDraft();
            step=new(){Operation="add",Target=target,Effect=effect,Index=count};steps.Add(step);
        }
        else {RememberDraft();step.Effect=effect;}
        RefreshRecipe();recipeGraph!.SelectTarget(target.Id,step);
    }

    private void RemoveDraftStep()
    {
        if(!viewingDraft || draftRecipe==null || recipeGraph?.Step is not {} selected)return;
        var removed=new HashSet<RecipeStep>();
        var outputs=new HashSet<string>();
        var effects=new HashSet<(string,string)>();
        foreach(var step in draftRecipe.Steps)
        {
            if(step!=selected && !outputs.Contains(step.Target.Id) && !(step.Target.OwnerId is {} owner && outputs.Contains(owner)) &&
                step.Inputs.All(input=>!outputs.Contains(input.Id)) &&
                !(step.Effect is {} fx && effects.Contains((step.Target.Id,fx.Id))) &&
                !(step.SourceEffectId is {} source && effects.Contains((step.Target.Id,source))))continue;
            removed.Add(step);
            foreach(var output in step.Outputs)outputs.Add(output.Id);
            if(step.BranchId!=null)outputs.Add(step.BranchId);
            if(step.Operation=="add" && step.Effect!=null)effects.Add((step.Target.Id,step.Effect.Id));
        }
        RememberDraft();
        draftRecipe.Steps.RemoveAll(removed.Contains);
        RefreshRecipe();
    }
}
