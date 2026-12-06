using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Cuttr.App;

public partial class MainWindow
{
    private sealed record RecipeChoice(string Id,string Label)
    {
        public override string ToString()=>Label;
    }

    private string PickRecipeInput(string title,string prompt,List<RecipeChoice> choices,string? preferred=null)
    {
        if(choices.Count==0)throw new InvalidDataException(prompt+" — no matching target in this project.");
        var dialog=new Window {Owner=Shell,Title=title,Width=410,SizeToContent=SizeToContent.Height,
            ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        LicenseWindowParts.ApplyTheme(dialog);
        var panel=new StackPanel{Margin=new(14)};
        var picker=new ComboBox {ItemsSource=choices,SelectedIndex=Math.Max(0,choices.FindIndex(c=>c.Id==preferred)),Margin=new(0,6,0,12)};
        Identify(picker,prompt);panel.Children.Add(Text(prompt));panel.Children.Add(picker);
        var confirm=Button(L.Get("BJaoU2"),()=>dialog.DialogResult=true);
        confirm.IsDefault=true;panel.Children.Add(confirm);dialog.Content=panel;
        if(dialog.ShowDialog()!=true)throw new OperationCanceledException();
        return ((RecipeChoice)picker.SelectedItem).Id;
    }

    private async Task ApplyDraftRecipe()
    {
        if(!viewingDraft || draftRecipe is not {Steps.Count:>0} recipe || !EditingLayers || mode!="Source" || busy)return;
        await RunBusy(L.Get("D9l7Jj"), async token=>
        {
            // Work on a private copy so cancelling a late mask prompt also undoes earlier steps.
            var work=HistoryCodec.Restore(CaptureSnapshot());
            var targets=new Dictionary<string,string>();
            var effectIds=new Dictionary<(string,string),string>();
            for(int i=0;i<recipe.Steps.Count;i++)
            {
                token.ThrowIfCancellationRequested();
                var step=recipe.Steps[i];
                var title=L.Format("CN1KLB",i+1,recipe.Steps.Count);
                try
                {
                    string Resolve(RecipeTarget target)
                    {
                        if(targets.TryGetValue(target.Id,out var mapped))return mapped;
                        var candidates=RecipeCandidates(work,step).ToList();
                        var choices=candidates.Select(c=>new RecipeChoice(c.Id,candidates.Count(other=>other.Name==c.Name)>1
                            ? c.Name+" · "+c.Id : c.Name)).ToList();
                        var preferred=candidates.Find(c=>c.Name==target.Name) ?? candidates.Find(c=>c.Id==selectedLayerId);
                        string chosen=PickRecipeInput(title,L.Format("DUxs8K",target.Name),choices,preferred?.Id);
                        targets.Add(target.Id,chosen);
                        return chosen;
                    }
                    if(step.Target.Kind=="reconstruction" && !targets.ContainsKey(step.Target.Id))
                        work=await BindRecipeAttachment(work,step.Target,targets,title,token);
                    string id=Resolve(step.Target);
                    if(step.Operation=="workingCopy" || step.Effect!=null && work.Layers.Find(l=>l.Id==id)?.IsInitialImage==true)
                    {
                        work=await worker.Send<Document>("recipe_working_copy",work,options:new{layerId=id},token:token);
                        id=work.RecipeSteps![^1].Outputs.Single().Id;
                        if(step.Operation=="workingCopy"){targets.Add(step.Outputs.Single().Id,id);continue;}
                        targets[step.Target.Id]=id;
                    }
                    if(step.Operation is "faceExtract" or "eyeDivision")
                    {
                        work=await RunFaceStep(work,step,id,title,token);
                        var recorded=work.RecipeSteps![^1];
                        foreach(var output in step.Outputs)
                            if(recorded.Outputs.Find(p=>p.Role==output.Role || output.Role=="fill" && p.Role=="base") is {} match)targets.Add(output.Id,match.Id);
                        if(step.BranchId!=null)targets.Add(step.BranchId,recorded.BranchId!);
                        if(step.ReconstructionEffectId!=null)
                            effectIds.Add((step.Outputs.Single(p=>p.Role=="patch").Id,step.ReconstructionEffectId),recorded.ReconstructionEffectId!);
                    }
                    else if(step.Operation is "divide" or "split" or "divideModel")
                        work=await ReplaySplit(work,step,id,targets,title,token);
                    else if(step.Operation=="extract")
                    {
                        var owner=work.Layers.Single(l=>l.Reconstructions.Any(p=>p.Id==id));
                        var mask=RecipeMask(work,id,step.Outputs[0].Name,title,step.Mask);
                        var source=new {layerId=owner.Id,attachmentId=id,effectId=effectIds[(step.Target.Id,step.SourceEffectId!)],step.UseEffectMask};
                        work=await worker.Send<Document>("extract_from_reconstruction",work,path:mask.Path,token:token,
                            options:new {source,name=step.Outputs[0].Name,recipeMask=mask.Saved});
                        targets.Add(step.Outputs[0].Id,work.RecipeSteps![^1].Outputs[0].Id);
                    }
                    else if(step.Operation is "mergeDown" or "mergeIslands")
                    {
                        var inputs=step.Inputs.Select(Resolve).ToList();
                        work=await worker.Send<Document>("recipe_merge",work,token:token,options:new
                            {inputs,name=step.Outputs[0].Name,islands=step.Operation=="mergeIslands"});
                        targets.Add(step.Outputs[0].Id,work.RecipeSteps![^1].Outputs[0].Id);
                    }
                    else
                        work=await ReplayEffect(work,step,id,effectIds,token);
                }
                catch(Exception ex) when(ex is not OperationCanceledException)
                {throw new InvalidDataException(title+" — "+ex.Message,ex);}
            }
            token.ThrowIfCancellationRequested();
            if(recipe.StackOrder is {Count:>0} order)
                LayerStack.ApplyRecipeOrder(work,order.Where(targets.ContainsKey).Select(id=>targets[id]));
            document=work;graph.Bind(work);MarkEdited(false);SetMode("Source");
            RefreshInspector();L.Set(status,"Text",L.Format("EfeRjk",recipe.Steps.Count));
        });
    }

    private static IEnumerable<RecipeTarget> RecipeCandidates(Document doc,RecipeStep step)
    {
        if(step.Target.Kind=="folder")
            return doc.LayerFolders.Where(f=>f.Scope=="Source" && !f.IsInitialImages).Select(f=>RecipeReference(doc,f));
        if(step.Target.Kind=="reconstruction")
            return doc.Layers.SelectMany(l=>l.Reconstructions.Select(p=>PatchReference(l,p)));
        return doc.Layers.Where(l=>step.Target.Kind=="group" ? l.Kind=="group" && !l.IsInitialImage :
            l.Kind!="group" && l.HasPixels)
            .Select(l=>RecipeReference(doc,l));
    }

    private async Task<Document> BindRecipeAttachment(Document work,RecipeTarget target,Dictionary<string,string> targets,
        string title,CancellationToken token)
    {
        string? mappedOwner=target.OwnerId!=null?targets.GetValueOrDefault(target.OwnerId):null;
        var layers=work.Layers.Where(l=>l.VectorSource!=null && (mappedOwner==null || l.Id==mappedOwner)).ToList();
        var choices=layers.SelectMany(l=>l.Reconstructions.Select(p=>new RecipeChoice(p.Id,PatchReference(l,p).Name))).ToList();
        choices.AddRange(layers.Select(l=>new RecipeChoice(l.Id,$"{l.Name} · Attach PNG ({l.Width} × {l.Height})…")));
        string id=PickRecipeInput(title,L.Format("DUxs8K",target.Name),choices);
        if(layers.Find(l=>l.Id==id) is {} owner)
        {
            var file=new OpenFileDialog{Title=$"{owner.Name} · Reconstruction PNG ({owner.Width} × {owner.Height})",Filter=L.Get("BlyMfl")};
            if(file.ShowDialog(Shell)!=true)throw new OperationCanceledException();
            work=await worker.Send<Document>("recipe_attach",work,path:file.FileName,options:new{layerId=id},token:token);
            id=work.Layers.Single(l=>l.Id==owner.Id).Reconstructions[^1].Id;
        }
        targets.Add(target.Id,id);
        return work;
    }

    private sealed record MaskInput(string? Path=null,string? RegionId=null,RecipeMaskData? Saved=null,bool Find=false);
    private MaskInput RecipeMask(Document doc,string id,string name,string title,RecipeMaskData? saved=null,bool allowSam=false)
    {
        var regions=doc.SourceRegions.Where(r=>r.LayerId==id && !r.IsAlpha && !r.Deleted && r.Contours.Count>0).ToList();
        if(regions.Count>0 || saved!=null || allowSam)
        {
            var choices=regions.Select(r=>new RecipeChoice(r.Id,r.DisplayName??r.Prompt)).ToList();
            choices.Add(new("",L.Get("DvPng1")));
            if(allowSam)choices.Insert(0,new("sam",L.Format("ArFind",name)));
            if(saved!=null)choices.Insert(0,new("saved-mask",L.Get("DcbkMP")));
            string picked=PickRecipeInput(title,L.Format("BgI2by",name),choices,saved!=null?"saved-mask":regions.Find(r=>r.Prompt==name)?.Id??(allowSam?"sam":""));
            if(picked=="saved-mask")return new(Saved:saved);
            if(picked=="sam")return new(Find:true);
            if(picked!="")return new(RegionId:picked);
        }
        return PickMaskFile(title,name);
    }
    private MaskInput PickMaskFile(string title,string name)
    {
        var file=new OpenFileDialog{Title=title+" — "+L.Format("BgI2by",name),Filter=L.Get("BlyMfl")};
        if(file.ShowDialog(Shell)!=true)throw new OperationCanceledException();
        return new(Path:file.FileName);
    }

    private sealed record FoundRecipeMask(RecipeMaskData Mask,string Preview);
    private async Task<MaskInput> FindRecipeMask(Document work,string id,string name,string title,CancellationToken token)
    {
        FoundRecipeMask found;
        try { found=await worker.Send<FoundRecipeMask>("recipe_find_mask",work,options:new{layerId=id,prompt=name},token:token); }
        catch(Exception ex) when(ex is not OperationCanceledException)
        {
            if(MessageBox.Show(Shell,ex.Message+"\n\n"+L.Get("ArSwap"),title,MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)
                throw new OperationCanceledException();
            return PickMaskFile(title,name);
        }
        var bitmap=await Controls.ImageAssetCache.GetAsync(worker.Asset(found.Preview));
        token.ThrowIfCancellationRequested();
        var dialog=new Window {Owner=Shell,Title=title+" · "+name,Width=640,Height=510,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        LicenseWindowParts.ApplyTheme(dialog);
        var root=new DockPanel();var actions=new WrapPanel();
        bool replace=false;
        actions.Children.Add(Button(L.Get("ArUseM"),()=>dialog.DialogResult=true));
        actions.Children.Add(Button(L.Get("DvPng1"),()=>{replace=true;dialog.DialogResult=true;}));
        var photo=new Image{Source=bitmap,Stretch=System.Windows.Media.Stretch.Uniform};
        var scroll=new ScrollViewer{Content=photo,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var actual=new CheckBox{Content="1:1",Margin=new(12,4,0,4)};
        actual.Click+=(_,_)=>{
            bool full=actual.IsChecked==true;
            photo.Width=full?bitmap.PixelWidth:double.NaN;photo.Height=full?bitmap.PixelHeight:double.NaN;
            scroll.HorizontalScrollBarVisibility=scroll.VerticalScrollBarVisibility=full?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled;
        };
        actions.Children.Add(actual);DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);root.Children.Add(scroll);dialog.Content=root;
        if(dialog.ShowDialog()!=true)throw new OperationCanceledException();
        return replace?PickMaskFile(title,name):new(Saved:found.Mask);
    }

    private async Task<Document> ReplaySplit(Document work,RecipeStep step,string sourceId,
        Dictionary<string,string> targets,string title,CancellationToken token)
    {
        if(step.Operation=="divide")
        {
            var mask=RecipeMask(work,sourceId,step.FirstName!,title,step.Mask,allowSam:true);
            if(mask.Find)mask=await FindRecipeMask(work,sourceId,step.FirstName!,title,token);
            Task<DivisionResult> Divide(bool separate)=>worker.Send<DivisionResult>("divide_layer",work,path:mask.Path,token:token,
                options:new {layerId=sourceId,step.FirstName,step.RemainderName,mask.RegionId,recipeMask=mask.Saved,step.IslandAreaPercent,
                    step.MinLoopArea,step.FirstOnTop,step.AlphaMagnetPx,step.OutlineExpansionPx,step.FillDefaults,splitRemainder=separate,reportIslands=true});
            var result=await Divide(step.SplitRemainder);
            bool separate=step.SplitRemainder;
            work=result.Document;
            var created=work.RecipeSteps![^1];
            targets.Add(step.Outputs[0].Id,created.Outputs[0].Id);
            if(step.BranchId!=null)targets.Add(step.BranchId,created.BranchId!);
            if(!separate || created.Outputs.Count==2 && step.Outputs.Count==2)
                targets.Add(step.Outputs[1].Id,created.Outputs[1].Id);
            else
            {
                // Different artwork can produce different islands. Bind unambiguous labels
                // now and let the user choose a missing counterpart if a later step uses it.
                foreach(var output in step.Outputs.Skip(1))
                    if(created.Outputs.Skip(1).SingleOrDefault(p=>p.Name==output.Name) is {} match)
                        targets.Add(output.Id,match.Id);
            }
            return work;
        }
        if(step.Operation=="divideModel")
        {
            var inputs=new List<object>();
            var remainder=step.Outputs.FirstOrDefault(o=>o.Id==step.RemainderId);
            var fill=step.RemainderFillMask??remainder?.FillMask;
            foreach(var output in step.Outputs.Where(o=>o.Id!=step.RemainderId && o.Role?.StartsWith("remainder:")!=true))
            {
                var mask=RecipeMask(work,sourceId,output.Name,title,output.Mask);
                inputs.Add(new {output.Name,mask.Path,mask.RegionId,mask.Saved,
                    fillShape=output.FillMask==null?null:new {saved=output.FillMask},
                    jointFills=output.JointFills?.Select(maskData=>new {saved=maskData})});
            }
            var result=await worker.Send<DivisionResult>("divide_model",work,token:token,options:new {
                layerId=sourceId,masks=inputs,step.RemainderName,step.IslandAreaPercent,step.MinLoopArea,step.HairCut,step.SplitRemainder,step.AlphaMagnetPx,step.OutlineExpansionPx,step.FillDefaults,
                jointBlurPx=step.JointBlurPx??10,jointScalePercent=step.JointScalePercent??90,
                remainderFill=fill==null?null:new {saved=fill},
                remainderJointFills=step.RemainderJointFills?.Select(maskData=>new {saved=maskData})});
            var created=result.Document.RecipeSteps![^1];
            var namedOutputs=created.Outputs.Where(o=>o.Role?.StartsWith("remainder:")!=true).ToList();
            var expected=step.Outputs.Where(o=>o.Id!=step.RemainderId && o.Role?.StartsWith("remainder:")!=true).ToList();
            if(namedOutputs.Count!=expected.Count)throw new InvalidDataException(L.Get("MpDiff"));
            foreach(var (from,to) in expected.Zip(namedOutputs))targets.Add(from.Id,to.Id);
            var remainders=created.Outputs.Except(namedOutputs).ToList();
            foreach(var output in step.Outputs.Except(expected))
            {
                var match=remainders.Count==1 && step.Outputs.Count-expected.Count==1 ? remainders[0]
                    : remainders.FirstOrDefault(o=>o.Name==output.Name);
                if(match!=null)targets.Add(output.Id,match.Id);
            }
            if(step.BranchId!=null)targets.Add(step.BranchId,created.BranchId!);
            return result.Document;
        }
        var masks=new List<object>();
        foreach(var output in step.Outputs.Where(p=>p.Id!=step.RemainderId))
        {
            var mask=RecipeMask(work,sourceId,output.Name,title,output.Mask);
            masks.Add(new {output.Name,mask.Path,mask.RegionId,mask.Saved});
        }
        work=await worker.Send<Document>("recipe_split",work,options:new{layerId=sourceId,masks,
            hasRemainder=step.RemainderId!=null},token:token);
        var split=work.RecipeSteps![^1];
        var named=split.Outputs.Where(o=>o.Id!=split.RemainderId).ToList();
        foreach(var (from,to) in step.Outputs.Where(o=>o.Id!=step.RemainderId).Zip(named))
            targets.Add(from.Id,to.Id);
        if(step.RemainderId!=null)targets.Add(step.RemainderId,split.RemainderId!);
        return work;
    }

    private async Task<Document> ReplayEffect(Document work,RecipeStep step,string id,
        Dictionary<(string,string),string> effectIds,CancellationToken token)
    {
        var layer=work.Layers.Find(l=>l.Id==id);
        var folder=work.LayerFolders.Find(f=>f.Id==id);
        var patchOwner=work.Layers.FirstOrDefault(l=>l.Reconstructions.Any(p=>p.Id==id));
        var patch=patchOwner?.Reconstructions.Find(p=>p.Id==id);
        object target=(object?)layer ?? (object?)folder ?? patch ?? throw new InvalidDataException("Missing effect target.");
        var stack=FxOwner(target).Stack;
        var before=stack.Select(LayerRecipe.Parameters).ToList();
        var effect=LayerRecipe.Parameters(step.Effect!);
        var key=(step.Target.Id,effect.Id);
        if(step.Operation=="add")
        {
            effect.Id=Guid.NewGuid().ToString("N");
            if(effect.Kind=="reconstruction")
            {
                if(patch==null)throw new InvalidDataException("Choose a reconstruction attachment for this effect.");
                var current=stack.FirstOrDefault(e=>e.Kind=="reconstruction" && !effectIds.Values.Contains(e.Id));
                if(current!=null)
                {
                    effect.Shape=current.Shape;effect.Id=current.Id;stack.Remove(current);
                }
                else
                {
                    var fresh=await worker.Send<LayerEffect>("new_reconstruction_effect",work,token:token,options:new
                    {layerId=patchOwner!.Id,attachmentId=patch.Id,recipeMask=step.Mask,recipeReplay=true,
                        outline=effect.Get("outlinePx",0),feather=effect.Get("featherPx",0)});
                    effect.Shape=fresh.Shape;
                }
            }
            effectIds.Add(key,effect.Id);
            // Existing effects on the destination retain their relative order.
            var ours=effectIds.Where(k=>k.Key.Item1==step.Target.Id).Select(k=>k.Value).ToHashSet();
            var following=stack.Where(e=>ours.Contains(e.Id)).Skip(step.Index).FirstOrDefault();
            stack.Insert(following==null?stack.Count:stack.IndexOf(following),effect);
        }
        else
        {
            var current=stack.First(e=>e.Id==effectIds[key]);
            int position=stack.IndexOf(current);
            if(step.Operation=="remove"){stack.RemoveAt(position);effectIds.Remove(key);}
            else if(step.Operation=="edit")
            {
                effect.Id=current.Id;effect.Shape=current.Shape;stack[position]=effect;
            }
            else
            {
                var owned=effectIds.Where(k=>k.Key.Item1==step.Target.Id).Select(k=>k.Value).ToHashSet();
                var positions=stack.Select((e,i)=>(e,i)).Where(pair=>owned.Contains(pair.e.Id)).ToList();
                int destination=positions[Math.Min(positions.Count-1,step.Index)].i;
                stack.RemoveAt(position);stack.Insert(destination,current);
            }
        }
        LayerRecipe.RecordChanges(work,RecipeReference(work,target),before,stack);
        if(step.Operation=="add" && step.Mask!=null && work.RecipeSteps!.LastOrDefault(s=>s.Operation=="add" &&
            s.Target.Id==id && s.Effect?.Id==effect.Id) is {} recorded)recorded.Mask=step.Mask;
        return await worker.Send<Document>("recipe_render_effects",work,token:token,
            options:new {layerId=patchOwner?.Id??layer?.Id});
    }
}
