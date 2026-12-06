using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunLayerWorkspaceTest()
    {
        var directory = Path.Combine(App.Artifacts, "layer-workspace");
        Directory.CreateDirectory(directory);
        var report = Path.Combine(directory, "report.json");
        var checks = new List<string>();
        void Check(bool success, string label)
        {
            if (!success) throw new InvalidOperationException(label);
            checks.Add(label);
        }
        static IEnumerable<DependencyObject> WalkControls(DependencyObject parent)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var nested in WalkControls(child))yield return nested;}
        }
        async Task WaitFor(Func<bool> ready, int seconds = 35)
        {
            var deadline=DateTime.UtcNow.AddSeconds(seconds);
            while(!ready() && DateTime.UtcNow<deadline) await Task.Delay(20);
            if(!ready())throw new TimeoutException("Timed out waiting for the curve renderer.");
        }

        async Task Picture(FrameworkElement visual,string file)
        {
            visual.UpdateLayout();await imageCanvas.WaitForImagesAsync();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Render);
            var bitmap=new RenderTargetBitmap((int)visual.ActualWidth,(int)visual.ActualHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=File.Create(Path.Combine(directory,file));encoder.Save(stream);
        }

        try
        {
            if(Environment.GetCommandLineArgs().Contains("--common-area-only"))
            {
                var filename=Environment.GetCommandLineArgs().Last();
                await OpenPath(filename);
                var foot=document!.Layers.Single(l=>l.Name=="Front foot");
                EditLayerOutline(foot);
                var contour=foot.LayerOutline!.Contours.First(c=>c.Vertices.Any(v=>foot.CommonAreas!.ContainsKey(v.Id)));
                var anchors=contour.Vertices;
                var end=anchors.Select((v,i)=>(v,i)).First(item=>foot.CommonAreas!.TryGetValue(item.v.Id,out var setting) &&
                    setting.Seams.Count==1 && item.v.SeamId!=null && anchors[(item.i+anchors.Count-1)%anchors.Count].SeamId!=null);
                imageCanvas.SelectElements([end.v]);RefreshAnchorInspector();
                Check(commonPage.IsEnabled,"Stitched ankle anchor enables Common area");
                layerPages.SelectedItem=commonPage;UpdateLayout();
                var panel=(StackPanel)((ScrollViewer)commonPage.Content).Content;
                Check(panel.Children.OfType<CheckBox>().Count(c=>c.IsChecked==true)==1 &&
                    panel.Children.OfType<CheckBox>().Any(c=>c.IsChecked==false),"Only the designated ankle edge is checked");
                Check(panel.Children.OfType<Slider>().Select(s=>s.Value).SequenceEqual(new[]{12d,6d}),"Saved range and feather appear in source pixels");
                var free=anchors.Where((v,i)=>v.SeamId==null && anchors[(i+anchors.Count-1)%anchors.Count].SeamId==null).First();
                imageCanvas.SelectElements([free]);RefreshAnchorInspector();
                Check(!commonPage.IsEnabled,"Unstitched outline anchor disables Common area");
                var remainder=document.Layers.Single(l=>l.Name=="Body remainder");
                var footSeams=anchors.Select(v=>v.SeamId).OfType<string>().ToHashSet();
                var stitch=remainder.LayerOutline!.Contours.SelectMany(c=>c.Vertices)
                    .First(v=>v.SeamId!=null && footSeams.Contains(v.SeamId));
                await EditFillerOutline(remainder);
                var fillAnchors=remainder.FillerOutline!.Contours.SelectMany(c=>c.Vertices)
                    .Where(v=>v.X==stitch.X && v.Y==stitch.Y).ToHashSet();
                imageCanvas.FitSelection(new Rect(remainder.Left+stitch.X-30,remainder.Top+stitch.Y-30,60,60));
                var hit=new Point(imageCanvas.ActualWidth/2,imageCanvas.ActualHeight/2);
                imageCanvas.StartVertexGesture(hit,MouseButton.Left,1,ModifierKeys.None);
                imageCanvas.EndVertexGesture(hit,MouseButton.Left);
                Check(imageCanvas.SelectedVertex is {} pickedFill && fillAnchors.Contains(pickedFill) &&
                    pickedFill.Id!=stitch.Id && commonPage.IsEnabled,
                    "One click on an overlapping Body remainder fill marker detects its outline stitch");
                layerPages.SelectedItem=commonPage;
                var stitchedPanel=(StackPanel)((ScrollViewer)commonPage.Content).Content;
                Check(stitchedPanel.Children.OfType<CheckBox>().Any(c=>c.Content.ToString()!.StartsWith(foot.Name)),
                    "The detected stitch lists Front foot as its neighbor");
                var edgeMode=WalkControls(layerHeader).OfType<RadioButton>().Single(r=>r.ToolTip?.ToString()==L.Get("SelEdg"));
                edgeMode.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(imageCanvas.EditDomain==RegionEditDomain.Curves && imageCanvas.ActiveRegionId==remainder.LayerOutline.Id,
                    "Edge switches from Fill shape to the layer outline");
                var loopAtStitch=remainder.LayerOutline.Contours.Single(c=>c.Vertices.Contains(stitch)).Vertices;
                var other=loopAtStitch[(loopAtStitch.IndexOf(stitch)+1)%loopAtStitch.Count];
                var midX=(stitch.X+3*stitch.OutX+3*other.InX+other.X)/8;
                var midY=(stitch.Y+3*stitch.OutY+3*other.InY+other.Y)/8;
                imageCanvas.FitSelection(new Rect(remainder.Left+midX-15,remainder.Top+midY-15,30,30));
                Check(imageCanvas.PickEdge(hit,ModifierKeys.None) && imageCanvas.SelectedCurve==stitch && commonPage.IsEnabled,
                    "Picking the shared ankle segment enables Common area");
                layerPages.SelectedItem=commonPage;
                var edgePanel=(StackPanel)((ScrollViewer)commonPage.Content).Content;
                Check(edgePanel.Children.OfType<Slider>().Single().Value==30,"A new common edge defaults to 30 document pixels");
                edgePanel.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await WaitFor(()=>!busy,150);
                Check(remainder.CommonEdgeWidths?.GetValueOrDefault(stitch.SeamId!)==30 &&
                    imageCanvas.SelectedCurve?.SeamId==stitch.SeamId && commonPage.IsSelected,
                    "Applying an extrusion stores its distance on the selected edge and preserves the selection");
                Check(App.UiErrorCount==0,"Common area inspector completes without dispatcher errors");
                File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
                Application.Current.Shutdown();return;
            }
            if(Environment.GetCommandLineArgs().Contains("--face-extract-only"))
            {
                string example=Path.Combine(App.Root,"example","fringemain");
                var recipe=LayerRecipe.Read(Path.Combine(example,"Face extract.cuttr-recipe.json"));
                Check(recipe.Steps is [{Operation:"faceExtract",EyeStage.Operation:"eyeDivision"}] &&
                    recipe.Steps[0].SkinPrompt==LayerRecipe.FaceSkinPrompt,"One recipe node carries the entire face package");
                await OpenPath(Path.Combine(example,"goblin girl.cuttr"));
                ToggleRecipe();SetDraft(recipe,"Face extract",false);
                var accept=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
                accept.Tick+=(_,_)=>{
                    var input=Shell.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible && w.Content is StackPanel p &&
                        p.Children.OfType<ComboBox>().Any() && p.Children.OfType<Button>().Any(b=>b.IsDefault));
                    if(input!=null)input.DialogResult=true;
                };
                accept.Start();
                try { await ApplyDraftRecipe(); } finally { accept.Stop(); }
                var step=document!.RecipeSteps![^1];
                Check(step.Operation=="faceExtract" && step.EyeStage!=null,"The desktop applies and records the compound step");
                SourceLayer Part(string role)=>document.Layers.Single(l=>l.Id==step.Outputs.Single(o=>o.Role==role).Id);
                var source=document.Layers.Single(l=>l.Id==step.Target.Id);
                var retained=Part("head:0");var fill=Part("base");
                Check(fill.Reconstructions.Single().Prompt==LayerRecipe.FaceSkinPrompt &&
                    fill.Reconstructions.Single().Effects.Single().Id==step.ReconstructionEffectId &&
                    fill.FillerOutline!=null && retained.EyeSourceId==Part("eyes").Id,"Registered reconstruction and eye dependency survive worker deserialization");
                collapsedGroups.Clear();RefreshList();
                var rows=layerList.Items.OfType<ListBoxItem>().ToList();
                var lineage=new[]{source,retained,Part("base")}.Select(l=>rows.Single(r=>Equals(r.Tag,l))).ToList();
                Check(lineage.Zip(lineage.Skip(1)).All(pair=>rows.IndexOf(pair.First)<rows.IndexOf(pair.Second) &&
                    ((Border)pair.First.Content).Margin.Left<((Border)pair.Second.Content).Margin.Left),
                    "HeadNew is shown before head no eyes and its base, each generation deeper");
                Check(AboutWindow.PromptList().Contains(LayerRecipe.FaceSkinPrompt),"About includes the package prompt");
                File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
                Application.Current.Shutdown();return;
            }
            Check(FontFamily.Source=="Verdana" && saveButton.FontFamily.Source=="Verdana","Window and toolbar use Verdana");
            const int width = 64, height = 48;
            var pixels = new byte[width * height * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 80;
                pixels[i + 1] = 100;
                pixels[i + 2] = 120;
                pixels[i + 3] = 255;
            }
            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            var image = Path.Combine(directory, "figure.png");
            using (var stream = File.Create(image)) png.Save(stream);
            bool testFileProgress=Environment.GetCommandLineArgs().Contains("--file-progress-only");
            var importing=OpenPath(image);
            if(testFileProgress)Check(fileProgress.IsVisible && fileProgress.FileName.Text=="figure.png",
                "Importing a PNG opens the file progress screen");
            await importing;
            var layer = document!.Layers.Single();
            Check(EditingLayers && mode == "Source" && modeButtons["Output"].Visibility == Visibility.Visible && modeButtons["Nodes"].Visibility==Visibility.Collapsed && !inspectorTabs.Items.Contains(curveEditorTab),
                "PNG opens in one layer stack and can export immediately");
            Check(exportButton.IsEnabled && layer.IsInitialImage &&
                  document.LayerFolders.Single(f=>f.Id==layer.FolderId).IsInitialImages,
                "The PNG opens as a read-only initial image");
            if(Environment.GetCommandLineArgs().Contains("--stack-only"))
            {
                string Mask(string name,Int32Rect area)
                {
                    var values=new byte[width*height];
                    for(int y=area.Y;y<area.Y+area.Height;y++)
                        Array.Fill(values,(byte)255,y*width+area.X,area.Width);
                    var encoder=new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width,height,96,96,PixelFormats.Gray8,null,values,width)));
                    string path=Path.Combine(directory,name);
                    using var stream=File.Create(path);
                    encoder.Save(stream);
                    return path;
                }
                SourceLayer Part(string name)=>document!.Layers.Single(item=>item.Name==name);
                string[] CanvasNames()=>imageCanvas.DisplayedItems.Select(item=>document!.Layers.Single(l=>l.Id==item.Id).Name).ToArray();
                string[] Rows()=>layerList.Items.OfType<ListBoxItem>()
                    .Select(row=>row.Tag).OfType<SourceLayer>().Select(item=>item.Name).ToArray();
                await DivideLayer(layer,"Arm","Body",Mask("stack-arm.png",new(18,13,16,14)),firstOnTop:true);
                await DivideLayer(Part("Body"),"Leg","Torso",Mask("stack-leg.png",new(0,0,9,height)),firstOnTop:true);
                var before=new[]{"Torso","Leg","Arm"};
                var after=new[]{"Leg","Arm","Torso"};
                Check(CanvasNames().SequenceEqual(before),"Splitting the body keeps its descendants behind the arm");
                stackLayersView.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(Rows().SequenceEqual(before.Reverse()),"Stack rows follow the canvas front to back");
                var armFolder=Part("Arm").FolderId;
                var steps=Json.Encode(document!.RecipeSteps);
                MoveInStack(Part("Leg"),Part("Torso"),false);
                MoveInStack(Part("Torso"),Part("Arm"),true);
                Check(CanvasNames().SequenceEqual(after) && Rows().SequenceEqual(after.Reverse()),"Interleaved branches follow the same canvas and row order");
                Check(Part("Arm").FolderId==armFolder && Json.Encode(document!.RecipeSteps)==steps,"Stack drag preserves branch membership and cut history");
                Undo();Undo();
                Check(CanvasNames().SequenceEqual(before),"Undo restores the stack");
                Redo();Redo();
                Check(CanvasNames().SequenceEqual(after),"Redo restores the reordered stack");
                creationLayersView.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(Array.IndexOf(Rows(),"Body")<Array.IndexOf(Rows(),"Torso") && Rows().Contains("Body"),
                    "Creation shows the latent body before its cut");
                var project=Path.Combine(directory,"stack.cuttr");
                await SaveTo(project);await OpenPath(project);
                Check(CanvasNames().SequenceEqual(after),"Project reload preserves the visible stack");
                var recipePath=Path.Combine(directory,"stack.cuttr-recipe.json");
                LayerRecipe.From(document!).Write(recipePath);
                var replay=LayerRecipe.Read(recipePath);
                document=null;dirty=false;undo.Clear();redo.Clear();
                await OpenPath(image);SetDraft(replay,null,false);
                var confirm=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
                confirm.Tick+=(_,_)=>
                {
                    var dialog=Shell.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible && w.Content is StackPanel p &&
                        p.Children.OfType<ComboBox>().Any() && p.Children.OfType<Button>().Any(b=>b.IsDefault));
                    if(dialog!=null)dialog.DialogResult=true;
                };
                confirm.Start();
                try { await ApplyDraftRecipe(); } finally { confirm.Stop(); }
                Check(CanvasNames().SequenceEqual(after),"Recipe replay remaps IDs and reproduces the stack");
                File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
                Application.Current.Shutdown();return;
            }
            if(Environment.GetCommandLineArgs().Contains("--art-edit-only"))
            {
                document=await worker.Send<Document>("recipe_working_copy",document,options:new{layerId=layer.Id});
                var child=document.Layers.Single(l=>l.VectorParentId==layer.Id);
                graph.Bind(document);SelectLayerRow(child);MarkEdited(false);
                modeButtons["Art"].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(PaintActive && PaintOwner?.Id==layer.Id && paintTab.IsSelected &&
                    layerList.Items.Count==1 && imageCanvas.DisplayedItems.Single().Id==layer.Id,
                    "Art edit targets the base behind the selected cut");
                Check(modeCaptions.Where(p=>p.Key!="Nodes").All(p=>!string.IsNullOrEmpty(p.Value.Text)),"Each workspace has a caption");
                SetPaintColor(Colors.Red);paintSize.Value=6;
                await CommitPaint("brush",[new Point(12,18),new Point(23,18)]);
                string painted=ArtSource!.Fingerprint;
                Check(painted!=layer.Fingerprint && ArtSource.BaseArtOriginal!=null,"Brush retains original artwork");
                paintTool.SelectedItem=PaintTool.Smudge;
                await CommitPaint("smudge",[new Point(21,18),new Point(32,18)]);
                var edited=ArtSource!.Fingerprint;
                Check(edited!=painted && document.Layers.Single(l=>l.Id==child.Id).Fingerprint!=child.Fingerprint,
                    "Smudge moves existing color and rebuilds the working copy");
                Undo();Check(ArtSource!.Fingerprint==painted,"Undo restores the previous stroke");
                Redo();Check(ArtSource!.Fingerprint==edited,"Redo restores the smudge");
                var artPath=Path.Combine(directory,"art-edit.cuttr");await SaveTo(artPath);await OpenPath(artPath);
                Check(mode=="Art" && PaintActive && ArtSource!.Fingerprint==edited,"Art edit survives saving and reopening");
                await Picture(this,"art-edit.png");
                SetMode("Output");Check(!PaintActive,"Output mode exits the paint tool");
                File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
                Application.Current.Shutdown();return;
            }
            if(Environment.GetCommandLineArgs().Contains("--reload-source-only"))
            {
                document=await worker.Send<Document>("recipe_working_copy",document,options:new{layerId=layer.Id});
                var originalRoot=document.Layers.Single(l=>l.Id==layer.Id);
                string childId=document.Layers.Single(l=>l.VectorParentId==layer.Id).Id;
                string oldChild=document.Layers.Single(l=>l.Id==childId).Fingerprint;
                SelectLayerRow(originalRoot);graph.Bind(document);MarkEdited(false);SetMode("Source");
                var familyPanel=(StackPanel)((ScrollViewer)familyPage.Content).Content;
                Check(originalRoot.IsLatent && familyPanel.Children.OfType<Button>().Any(b=>Equals(b.Content,L.Get("SrcRld"))),
                    "The latent source offers Reload source in Family");
                for(int i=0;i<pixels.Length;i+=4)pixels[i]=230;
                var revision=new PngBitmapEncoder();
                revision.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4)));
                var revisedPath=Path.Combine(directory,"revised.png");
                using(var stream=File.Create(revisedPath))revision.Save(stream);
                await ReloadSource(originalRoot,revisedPath);
                string revisedChild=document.Layers.Single(l=>l.Id==childId).Fingerprint;
                Check(revisedChild!=oldChild && selectedLayerId==layer.Id,"Reload updates dependent pixels and keeps the selected root");
                Undo();
                Check(document.Layers.Single(l=>l.Id==childId).Fingerprint==oldChild &&
                    document.Layers.Single(l=>l.Id==layer.Id).Image==originalRoot.Image,"One undo restores source and child");
                Redo();
                Check(document.Layers.Single(l=>l.Id==childId).Fingerprint==revisedChild,"Redo restores the replacement");
                File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
                Application.Current.Shutdown();return;
            }
            if(Environment.GetCommandLineArgs().Contains("--fill-primitives-only"))
            {
                document=await worker.Send<Document>("recipe_working_copy",document,options:new{layerId=layer.Id});
                var target=document.Layers.Single(l=>l.VectorParentId==layer.Id);
                string ownerId=target.Id;
                SelectLayerRow(target);graph.Bind(document);MarkEdited(false);SetMode("Source");
                foreach(var (kind,count) in new[]{("circle",4),("rectangle",4),("rounded_square",8)})
                {
                    target=document.Layers.Single(l=>l.Id==ownerId);
                    await InsertFillPrimitive(target,kind,new Rect(20,12,16,16));
                    var edited=document.Layers.Single(l=>l.Id==ownerId);
                    Check(imageCanvas.SelectedVertices.Count==count && imageCanvas.ActiveRegionId==edited.FillerOutline!.Id,
                        $"{kind} insertion selects its independent editable anchors");
                    var anchor=edited.FillerOutline!.Contours.Last().Vertices[0];
                    imageCanvas.SetEditDomain(RegionEditDomain.Loops);
                    imageCanvas.PickContour(new Point(anchor.X,anchor.Y));
                    Check(imageCanvas.DeleteRegionSelection() && edited.FillerOutline.Contours.Count==1,
                        $"{kind} can be deleted without removing the owner's other contour");
                    await WaitFor(()=>!busy && curveRenderLayerId==null);
                }
                Undo();
                Check(document.Layers.Single(l=>l.Id==ownerId).FillerOutline!.Contours.Count==2,
                    "Undo restores the deleted primitive");
                await Picture(this,"fill-primitives.png");
                File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
                Application.Current.Shutdown();return;
            }
            if(testFileProgress)
            {
                string progressProject=Path.Combine(directory,"Figure study.cuttr");
                var screenshots=new HashSet<string>();
                void CaptureProgress(string message,int current,int total,int? completedLayers,int? totalLayers,RegionWorkProgress? work)
                {
                    if(current<=0 || current>=total)return;
                    var name=L.InvariantText(message) switch
                    {
                        "Saving project images"=>"saving-project",
                        "Verifying project images"=>"opening-project",
                        _=>null
                    };
                    if(name==null || !screenshots.Add(name))return;
                    Dispatcher.Invoke(()=>
                    {
                        fileProgress.UpdateLayout();
                        var meter=fileProgress.Meter;
                        var fill=(FrameworkElement)meter.Template.FindName("PART_Indicator",meter);
                        Check(fileProgress.IsVisible && !meter.IsIndeterminate && fill.ActualWidth>0 &&
                            Math.Abs(fill.ActualWidth/meter.ActualWidth-(double)current/total)<.01,
                            $"The {name} progress bar visibly matches the worker count");
                        var frame=new RenderTargetBitmap((int)fileProgress.ActualWidth,(int)fileProgress.ActualHeight,96,96,PixelFormats.Pbgra32);
                        frame.Render(fileProgress);
                        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(frame));
                        using var stream=File.Create(Path.Combine(directory,name+".png"));encoder.Save(stream);
                    },System.Windows.Threading.DispatcherPriority.Background);
                }
                worker.Progress+=CaptureProgress;
                var saving=SaveTo(progressProject);
                Check(fileProgress.IsVisible && fileProgress.Meter.IsIndeterminate && fileProgress.Cancel.IsEnabled &&
                    !mainMenu.IsEnabled && fileProgress.FileName.Text==Path.GetFileName(progressProject),"Save starts with the filename, an activity bar and Cancel");
                await saving;
                Check(!fileProgress.IsVisible && mainMenu.IsEnabled && saveSummary?.IsVisible==true,"Save dismisses progress and shows the existing save receipt");
                saveSummary!.Close();
                var opening=OpenPath(progressProject);
                Check(fileProgress.IsVisible && Equals(fileProgress.Operation.Text,L.Get("Ekpmdd")),"Opening a project displays its own progress screen");
                await opening;
                worker.Progress-=CaptureProgress;
                Check(!fileProgress.IsVisible && document!.Layers.Single().Id==layer.Id && screenshots.Count==2,
                    "Save and open both render measured progress and the project round-trips");
                var previous=document;
                var cancelled=OpenPath(progressProject);
                fileProgress.Cancel.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await cancelled;
                Check(!fileProgress.IsVisible && !busy && mainMenu.IsEnabled && ReferenceEquals(previous,document),"Cancel restores the original workspace");
                var badFile=Path.Combine(directory,"damaged.cuttr");File.WriteAllText(badFile,"Invalid archive");
                bool rejected=false;
                try{await OpenPath(badFile);}catch(InvalidOperationException){rejected=true;}
                Check(rejected && !fileProgress.IsVisible && !busy && ReferenceEquals(previous,document),"A failed open clears the screen and preserves the current document");
                var exporting=ExportTo(Path.Combine(directory,"figure-export.psd"));
                Check(fileProgress.IsVisible && fileProgress.FileName.Text=="figure-export.psd","PSD export displays the destination file");
                await exporting;
                Check(File.Exists(Path.Combine(directory,"figure-export.psd")) && !fileProgress.IsVisible && App.UiErrorCount==0,
                    "Export completes and returns to the editor");
                var importingPsd=OpenPath(Path.Combine(directory,"figure-export.psd"));
                Check(fileProgress.IsVisible && Equals(fileProgress.Operation.Text,L.Get("BDBnam")),"PSD import shows the opening screen");
                await importingPsd;
                Check(!fileProgress.IsVisible && document!.Layers.Any(l=>l.HasPixels),"Imported PSD pixels reach the workspace");
                File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
                Application.Current.Shutdown();return;
            }
            if(Environment.GetCommandLineArgs().Contains("--toolbar-only"))
            {
                Check(!undoButton.IsEnabled && !redoButton.IsEnabled,"History buttons start disabled");
                var previous=document.Name;
                document.Name="Toolbar edit";MarkEdited(false);
                Check(undoButton.IsEnabled && !redoButton.IsEnabled,"An edit enables Undo");
                undoButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(document.Name==previous && !undoButton.IsEnabled && redoButton.IsEnabled,"Undo restores the document and enables Redo");
                redoButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(document.Name=="Toolbar edit" && undoButton.IsEnabled && !redoButton.IsEnabled,"Redo reapplies the edit");
                var bar=(Panel)undoButton.Parent;
                Check(bar.Children.OfType<ButtonBase>().Where(b=>b.Visibility==Visibility.Visible).All(b=>
                    b.Content is SheetIcon && b.ToolTip!=null &&
                    !string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(b))),
                    "Workspace buttons have icon masks, tooltips and accessible names");
                await Task.Delay(250);
                await Picture((FrameworkElement)bar.Parent,"workspace-toolbar.png");
                File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
                Application.Current.Shutdown();return;
            }
            void SetCut(SourceLayer target, int right, string name)
            {
                var corners = new Point[] { new(0, 0), new(right, 0), new(right, target.Height), new(0, target.Height) };
                document!.SourceRegions.Add(new BezierRegion
                {
                    LayerId = target.Id, Prompt = name, CacheKey = "manual:" + target.Fingerprint, Edited = true,
                    Contours = [new() { Vertices = corners.Select(p => new BezierVertex
                        { X = p.X, Y = p.Y, InX = p.X, InY = p.Y, OutX = p.X, OutY = p.Y }).ToList() }]
                });
                MarkEdited(true);
                RefreshInspector();
            }
            StackPanel PagePanel(TabItem page)
            {
                layerPages.SelectedItem=page;
                UpdateLayout();
                return (StackPanel)((ScrollViewer)page.Content).Content;
            }
            SetCut(layer, 30, "Arm");
            Check(PagePanel(familyPage).Children.OfType<TextBlock>().Any(t=>t.Text==L.Get("CxVWRt")) && LayerRowMenu(layer).Items.OfType<MenuItem>().Any(item=>L.InvariantText(item.Header.ToString()!)=="Divide…"),
                "Artwork shows its dependencies and retains Divide on its row");
            await DivideLayer(layer,"Arm","Body",regionId:document.SourceRegions.Last().Id);
            var splitArm = document!.Layers.Single(piece=>piece.Name=="Arm");
            var splitBody = document.Layers.Single(piece=>piece.Name=="Body");
            if(Environment.GetCommandLineArgs().Contains("--push-pull-only"))
            {
                SelectLayerRow(splitBody);
                RefreshInspector();
                async Task ApplyOffset(TabItem page,int amount)
                {
                    var panel=PagePanel(page);
                    var slider=WalkControls(panel).OfType<Slider>().Single(s=>
                        System.Windows.Automation.AutomationProperties.GetName(s)==L.Get("PpName"));
                    slider.Value=amount;
                    var button=WalkControls(panel).OfType<Button>().Single(b=>Equals(b.Content,L.Get("PpAppl")));
                    Check(button.IsEnabled,"A changed offset enables Apply");
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    await WaitFor(()=>!busy);
                }
                var fingerprint=splitBody.Fingerprint;
                await ApplyOffset(curvesPage,-3);
                Check(splitBody.LayerOutline!.PushPull==-3 && splitBody.Fingerprint!=fingerprint,
                    "Outline Push/Pull contracts the rendered layer");
                await ApplyOffset(fillerPage,4);
                Check(splitBody.LayerOutline.PushPull==-3 && splitBody.FillerOutline!.PushPull==4,
                    "Fill Push/Pull has its own saved value");
                Undo();
                var restored=document.Layers.Single(l=>l.Id==splitBody.Id);
                Check(restored.LayerOutline!.PushPull==-3 && restored.FillerOutline!.PushPull==0,
                    "Undo restores just the last shape modifier");
                Check(App.UiErrorCount==0,"Both Push/Pull controls render without dispatcher errors");
                File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
                Application.Current.Shutdown();return;
            }
            if(Environment.GetCommandLineArgs().Contains("--recipe-only"))
            {
                var recipeOverlay=new LayerEffect {Kind="ColorOverlay",Visible=false};
                recipeOverlay.Set("colorHex","#FF3366AA");
                await ChangeEffects(splitArm,()=>splitArm.Effects.Add(recipeOverlay));
                var recipeArm=document!.Layers.Single(l=>l.Id==splitArm.Id);
                var blur=new LayerEffect {Kind="BoxBlur",Visible=false};
                await ChangeEffects(recipeArm,()=>recipeArm.Effects.Add(blur));
                SourceLayer CurrentArm()=>document!.Layers.Single(l=>l.Id==splitArm.Id);
                recipeArm=CurrentArm();
                await ChangeEffects(recipeArm,()=>recipeArm.Effects.Reverse());
                recipeArm=CurrentArm();
                await ChangeEffects(recipeArm,()=>recipeArm.Effects.Single(f=>f.Id==recipeOverlay.Id).Set("opacity",.75));
                recipeArm=CurrentArm();
                await ChangeEffects(recipeArm,()=>recipeArm.Effects.RemoveAll(f=>f.Id==blur.Id));
                recipeArm=CurrentArm();
                recipeArm.Name="Forelimb";
                SetCut(recipeArm,12,"Hand");
                await DivideLayer(recipeArm,"Hand","Upper arm",regionId:document.SourceRegions.Last().Id);
                var folder=document!.LayerFolders.Single(f=>f.Id==document.Layers.Single(l=>l.Name=="Hand").FolderId);
                await ChangeEffects(folder,()=>folder.Effects.Add(new LayerEffect{Kind="BoxBlur",Visible=false}));
                string recipePath=Path.Combine(directory,"nested.cuttr-recipe.json");
                LayerRecipe.From(document).Write(recipePath);
                var recipe=LayerRecipe.Read(recipePath);
                Check(recipe.Steps.Select(s=>s.Operation).SequenceEqual(new[]{"divide","add","add","move","edit","remove","divide","add"}) &&
                    recipe.Steps[0].Mask is { Png.Length:>0 } && recipe.Steps[^2].Target.Id==recipe.Steps[0].Outputs[0].Id,
                    "Export retains chronological splits, settings and renamed layer dependencies");
                recipeButton!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(recipeWindow!.IsVisible && recipeGraph!.StepCount==recipe.Steps.Count && recipeGraph.ConnectionCount>=4 &&
                    recipeButton.Content is SheetIcon {Kind:"recipe",OpacityMask:ImageBrush},
                    "Recipe toolbar button opens the floating history and its step details");
                await Picture((FrameworkElement)recipeWindow.Content,"recipe-panel.png");
                document=null;dirty=false;undo.Clear();redo.Clear();
                string destinationImage=Path.Combine(directory,"larger-figure.png");
                var largePng=new PngBitmapEncoder();
                largePng.Frames.Add(BitmapFrame.Create(new TransformedBitmap(bitmap,new ScaleTransform(2,2))));
                using(var output=File.Create(destinationImage))largePng.Save(output);
                await OpenPath(destinationImage);
                string newRoot=document!.Layers.Single().Id;
                SetDraft(recipe,Path.GetFileName(recipePath),false);
                var accept=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
                int prompts=0;bool cancelSecond=false;
                accept.Tick+=(_,_)=>{
                    var input=Shell.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible && w.Content is StackPanel p &&
                        p.Children.OfType<ComboBox>().Any() && p.Children.OfType<Button>().Any(b=>b.IsDefault));
                    if(input!=null)input.DialogResult=!(cancelSecond && ++prompts==3);
                };
                accept.Start();
                try
                {
                    cancelSecond=true;await ApplyDraftRecipe();
                    Check(document.Layers.Count==1 && document.Layers[0].Id==newRoot,"Cancelled replay keeps the project intact");
                    cancelSecond=false;await ApplyDraftRecipe();
                }
                finally {accept.Stop();}
                var recreated=document.Layers.Single(l=>l.Name=="Arm");
                Check(recreated.VectorParentId==newRoot && recreated.Id!=splitArm.Id && recreated.Effects.Single().Id!=recipeOverlay.Id &&
                    recreated.Width==60 && !recreated.Effects.Single().Visible && recreated.Effects[0].Get("colorHex","")=="#FF3366AA" &&
                    recreated.Effects[0].Get("opacity",1d)==.75 &&
                    document.Layers.Single(l=>l.Name=="Hand").VectorParentId==recreated.Id &&
                    document.LayerFolders.Single(f=>f.Id==document.Layers.Single(l=>l.Name=="Hand").FolderId).Effects.Single().Kind=="BoxBlur",
                    "Cross-project replay maps nested parts and folder effects to fresh identities");
                Undo();Check(document!.Layers.Count==1,"One Undo removes the entire recipe application");
                Redo();Check(document!.RecipeSteps?.Count==recipe.Steps.Count,"Redo restores the applied recipe");
                var saved=Path.Combine(directory,"recipe-roundtrip.cuttr");
                await worker.Send<object>("save",document,path:saved);
                var reloaded=await worker.Send<Document>("load_workspace",path:saved);
                Check(Json.Encode(document.RecipeSteps)==Json.Encode(reloaded.RecipeSteps),"Saving and reopening retains exact recipe history");
                var untouched=CaptureSnapshot();
                StartRecipeDraft(false);
                RecipeStep AddDraftSplit(RecipeTarget target,string first,string rest)
                {
                    recipeGraph!.SelectTarget(target.Id,null);
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>{
                        var dialog=recipeWindow!.OwnedWindows.Cast<Window>().Single(w=>w.IsVisible);
                        var fields=((Panel)dialog.Content).Children.OfType<TextBox>().ToList();
                        fields[0].Text=first;fields[1].Text=rest;
                        ((Panel)dialog.Content).Children.OfType<Button>().Single(b=>b.IsDefault)
                            .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    }));
                    draftDivide!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    return draftRecipe!.Steps[^1];
                }
                var headBody=AddDraftSplit(draftRoot,"Head","Remainder");
                AddDraftSplit(headBody.Outputs[1],"Body","Legs");
                var hairFace=AddDraftSplit(headBody.Outputs[0],"Hair","Remainder");
                SaveDraftEffect(hairFace.Outputs[0],null,new LayerEffect{Kind="ColorOverlay",Visible=false});
                Check(recipeGraph!.StepCount==4 && recipeGraph.ConnectionCount==6 &&
                    draftRecipe!.Steps[1].Target.Id==headBody.Outputs[1].Id && draftRecipe.Steps[2].Target.Id==headBody.Outputs[0].Id &&
                    untouched.SequenceEqual(CaptureSnapshot()),"Draft splits and effects form independent branches without modifying the project");
                recipeGraph.SelectTarget(headBody.Target.Id,headBody);RemoveDraftStep();
                Check(draftRecipe!.Steps.Count==0 && untouched.SequenceEqual(CaptureSnapshot()),"Draft branch removal includes its descendants");
                UndoDraft();
                ShowRecipeMode(false);ShowRecipeMode(true);
                Check(recipeGraph.StepCount==4 && untouched.SequenceEqual(CaptureSnapshot()),"Draft Undo and switching views preserve both trees");
                string authoredPath=Path.Combine(directory,"head-and-body.cuttr-recipe.json");
                draftRecipe.Write(authoredPath);
                var exampleRecipe=LayerRecipe.Read(Path.Combine(App.Root,"example","Head body and hair.cuttr-recipe.json"));
                Check(LayerRecipe.Read(authoredPath).Steps.Count==4 && exampleRecipe.Steps.Count==3,
                    "The authored recipe and supplied Head, Body and Hair example open without project artwork or pre-existing masks");
                await Picture((FrameworkElement)recipeWindow.Content,"draft-tree.png");
                recipeWindow.Close();
                File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
                Application.Current.Shutdown();return;
            }
            if(Environment.GetCommandLineArgs().Contains("--fill-only"))
            {
                SelectLayerRow(splitArm);
                await EditFillerOutline(splitArm);
                RefreshInspector();
                PagePanel(fillerPage);
                SourceLayer Current()=>document!.Layers.Single(l=>l.Id==splitArm.Id);
                var owner=Current();
                Check(owner.FillerSettings is { SamplingRadius:21, DonorInset:9, DistanceBlur:20 } &&
                      owner.FillerIsSilhouette && owner.FillOccluderId==null,
                    "New artwork fillers use 21 px sampling, 9 px clearance, 20% blur and a full silhouette over transparent areas");
                await ChangeEffects(owner,()=>owner.Effects.Add(new LayerEffect{Kind="ColorOverlay",Visible=false}));
                UpdateLayout();
                Check(layerPages.SelectedItem==fillerPage,"Rendering a layer effect keeps the selected Filler tab");
                var folderIcons=layerPages.Items.OfType<TabItem>().SelectMany(page=>WalkControls(page).OfType<SheetIcon>())
                    .Where(icon=>icon.IsVisible && icon.ActualWidth==44 && icon.ActualHeight==44 && icon.OpacityMask is ImageBrush).Select(icon=>icon.Kind);
                Check(folderIcons.SequenceEqual(new[]{"familyFolder","curvesFolder","fillerFolder","merge","debugFolder"}),
                    "Each Inspector tab renders its own folder artwork above its label");
                var visibleControls=WalkControls(layerPages).OfType<Control>()
                    .Where(c=>c.IsVisible && c.IsEnabled && c.ActualHeight>0 && c.ActualWidth>0).ToArray();
                var sliders=visibleControls.OfType<Slider>().ToDictionary(
                    slider=>System.Windows.Automation.AutomationProperties.GetAutomationId(slider),slider=>slider.Value);
                Check(sliders.GetValueOrDefault("Samplingradius(px)")==21 &&
                      sliders.GetValueOrDefault("Occluderclearance(px)")==9 &&
                      sliders.GetValueOrDefault("Bluroverdistance(%)")==20 && visibleControls.OfType<ComboBox>().Any(),
                    "The rendered Filler tab shows enabled sampling, clearance, blur and underpaint controls");
                var rebuild=visibleControls.OfType<Button>().Single(b=>Equals(b.Content,L.Get("FsCalc")));
                await Picture((FrameworkElement)inspectorTab.Content,"inspector-filler.png");
                string beforeImage=Current().Image, beforeShape=Json.Encode(Current().FillerOutline!);
                liveFailure=new IOException("Previous preview failed.");
                rebuild.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(busy && layerList.IsEnabled && layerPages.IsEnabled && debugPage.IsEnabled &&
                      !saveButton.IsEnabled && toolbarCancelButton.IsEnabled,"Full fill leaves the layer list and Inspector interactive");
                layerList.SelectedItem=cachedLayerRows[document.Layers.Single(l=>l.Id==splitBody.Id)].Row;
                layerPages.SelectedItem=debugPage;
                inspectorOutlineButton!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var nameField=layerHeader.Children.OfType<TextBox>().Single();
                nameField.Focus();nameField.Text="Body draft";
                await WaitFor(()=>!busy && Current().Image!=beforeImage);
                Check(beforeShape==Json.Encode(Current().FillerOutline!),"Full recalculation preserves the editable filler");
                Check(selectedLayerId==splitBody.Id && layerPages.SelectedItem==debugPage &&
                      imageCanvas.ActiveRegionId==splitBody.LayerOutline!.Id && nameField.IsKeyboardFocused &&
                      nameField.Text=="Body draft","Render completion preserves the selected layer, tool, Inspector tab and name being typed");
                Keyboard.ClearFocus();
                var refitPanel=PagePanel(curvesPage);
                refitPanel.Children.OfType<Slider>().Single().Value=75;
                refitPanel.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(busy && layerPages.IsEnabled && layerList.IsEnabled,"Curve recalculation leaves navigation available");
                layerList.SelectedItem=cachedLayerRows[Current()].Row;
                layerPages.SelectedItem=fillerPage;
                var armName=layerHeader.Children.OfType<TextBox>().Single();
                armName.Focus();armName.Text="Forearm";Keyboard.ClearFocus();
                await WaitFor(()=>!busy);
                Check(document.Layers.Single(l=>l.Id==splitBody.Id) is {Name:"Body draft",CurveSensitivity:75} &&
                      selectedLayerId==splitArm.Id && layerPages.SelectedItem==fillerPage && Current().Name=="Forearm",
                      "Curve refit updates its original layer and retains concurrent navigation and renaming");
                var armLayer=Current();
                EditLayerOutline(armLayer);
                var anchor=armLayer.LayerOutline!.Contours.SelectMany(c=>c.Vertices).First(v=>v.SeamId!=null);
                imageCanvas.SelectElement(anchor);
                var rendering=UpdateCurveCut(armLayer);
                Check(busy && commonPage.IsEnabled,"A stitched anchor keeps the Common area tab accessible during an outline render");
                PagePanel(commonPage);
                await rendering;
                Check(layerPages.SelectedItem==commonPage && imageCanvas.SelectedVertex?.Id==anchor.Id,
                    "The open Common area tab and its anchor survive the outline render");
                var commonPanel=PagePanel(commonPage);
                commonPanel.Children.OfType<CheckBox>().First().IsChecked=true;
                commonPanel.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(busy && layerList.IsEnabled,"Applying a shared area keeps layer navigation available");
                layerList.SelectedItem=cachedLayerRows[document.Layers.Single(l=>l.Id==splitBody.Id)].Row;
                layerPages.SelectedItem=familyPage;
                await WaitFor(()=>!busy);
                Check(Current().CommonAreas?.ContainsKey(anchor.Id)==true && selectedLayerId==splitBody.Id &&
                    layerPages.SelectedItem==familyPage,"Shared-area recalculation preserves the newly selected layer and tab");
                Check(liveFailure==null && App.UiErrorCount==0,"The Inspector button recovers from a failed preview");
                File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
                Application.Current.Shutdown();return;
            }
            if(Environment.GetCommandLineArgs().Contains("--paint-only"))
            {
                var patch=new ReconstructionAttachment{Image=splitArm.Image, Left=splitArm.Left,Top=splitArm.Top,
                    Width=splitArm.Width,Height=splitArm.Height};
                splitArm.Reconstructions.Add(patch);
                string ownerId=splitArm.Id,patchId=patch.Id,originalPatch=patch.Image;
                SourceLayer Owner()=>document!.Layers.Single(l=>l.Id==ownerId);
                ReconstructionAttachment Patch()=>Owner().Reconstructions.Single(p=>p.Id==patchId);
                MarkEdited(false);RefreshList();
                layerList.SelectedItem=layerList.Items.OfType<ListBoxItem>().Single(i=>i.Tag==patch);
                paintToggle.IsChecked=true;RefreshPaintPanel();inspectorTabs.SelectedItem=paintTab;
                Check(PaintActive && PaintPatch?.Id==patch.Id,"Paint tab targets the selected reconstruction row");
                SetPaintColor(Colors.Red);paintSize.Value=6;
                await CommitPaint("brush",[new Point(9,9),new Point(14,9)]);
                Check(Patch().Paint!=null && Owner().Paint==null && Patch().Image==originalPatch,
                    "Brush writes only to reconstruction retouch data");
                string stroke=Patch().Paint!.Image;
                SetPaintSelection(new PaintBox(0,0,24,24));
                await CommitPaint("move",dx:7,dy:3);
                Check(Patch().PaintSelection?.X==7,"Paint and its marquee move together");
                await DeletePaint();Check(Patch().Paint==null,"Deleting selected retouch pixels clears the patch paint");
                Undo();Check(Patch().Paint!=null,"Undo recovers deleted reconstruction paint");
                Redo();Check(Patch().Paint==null,"Redo removes reconstruction paint again");
                Undo();Undo();
                Check(Patch().Paint?.Image==stroke,"Undo move recovers the original immutable stroke");
                var firstDab=CommitPaint("brush",[new Point(11,14)]);
                var nextDab=CommitPaint("brush",[new Point(18,16)]);
                await Task.WhenAll(firstDab,nextDab);
                Check(Patch().Paint!.Image!=stroke,"Rapid strokes finish in order");
                Undo();Check(Patch().Paint!.Image!=stroke,"Each queued stroke keeps its own undo step");
                Undo();Check(Patch().Paint!.Image==stroke,"Undoing both queued strokes restores the earlier paint");
                string archive=Path.Combine(directory,"retouch.cuttr");
                await worker.Send<System.Text.Json.JsonElement>("save",document,archive);
                var reopened=await worker.Send<Document>("load_workspace",path:archive);
                var restored=reopened.Layers.Single(l=>l.Id==ownerId).Reconstructions.Single();
                Check(restored.Paint!=null && File.Exists(worker.Asset(restored.Paint.Image)),
                    "Saved reconstruction retouch reopens with its own raster");
                foreach(var brush in TracerLab.Imaging.Brushes.ParametricBrushDefinition.CreateDefaults())
                    Check(RenderPaint([new Point(20,20)],brush,Colors.Red,12,.5,1,64,48,default)!=null,
                        $"{brush.Name} supports single-click dabs");
                Check(App.UiErrorCount==0,"Painting completes without dispatcher errors");
                File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
                Application.Current.Shutdown();return;
            }
            var joint = splitArm.LayerOutline!.Contours.SelectMany(contour=>contour.Vertices)
                .First(vertex=>vertex.JunctionId!=null && vertex.Y==0);
            var peer = splitBody.LayerOutline!.Contours.SelectMany(contour=>contour.Vertices)
                .Single(vertex=>vertex.JunctionId==joint.JunctionId);
            var oldJoint = new Point(joint.X+splitArm.Left,joint.Y+splitArm.Top);
            var destination = new Point(joint.X+7,joint.Y);
            var originalArmImage = splitArm.Image;
            var originalBodyImage = splitBody.Image;
            var junctionId = joint.JunctionId;
            EditLayerOutline(splitArm);
            var rename=layerHeader.Children.OfType<TextBox>().Single(b=>b.Uid=="LayerName");
            rename.Focus();rename.Text="Ramię 左";Keyboard.ClearFocus();
            Check(splitArm.Name=="Ramię 左" && document.Layers.Single(l=>l.Id==splitArm.Id)==splitArm,
                "The Inspector renames a layer without changing its identity");
            rename.Focus();rename.Text="Arm";Keyboard.ClearFocus();
            hideLayerGuides.IsChecked=true;
            Check(imageCanvas.DisplayedRegions.Count==0 && splitArm.ShowRegions && splitArm.ShowPoints,
                "The Layers toolbar hides all guides while preserving per-layer choices");
            hideLayerGuides.IsChecked=false;
            EditLayerOutline(splitArm);
            Check(layerPages.Items.Cast<TabItem>().Select(t=>L.InvariantText((string)t.Header))
                .SequenceEqual(new[]{"Family","Outline shape","Fill shape","Common area","Debug"}),"Layer Inspector has five ordered tabs");
            var parentCard=PagePanel(familyPage).Children.OfType<Button>().Single();
            Check(parentCard.Content is DockPanel card && card.Children.OfType<Image>().Any() &&
                rename.BorderThickness==new Thickness(0),"Family links include artwork and the layer name is borderless");
            layerPages.SelectedItem=debugPage;
            UpdateLayout();
            var reportSurface=(DockPanel)((ScrollViewer)debugPage.Content).Content;
            var grip=reportSurface.Children.OfType<Thumb>().Single();
            var oldHeight=reportSurface.ActualHeight;
            grip.RaiseEvent(new DragDeltaEventArgs(0,120){RoutedEvent=Thumb.DragDeltaEvent});
            Check(reportSurface.Height>=oldHeight+120 && double.IsInfinity(inspectorColumn.MaxWidth),
                "The anchor report and Inspector can be enlarged beyond their old limits");
            string AnchorReport() => anchorDetails!.Text;
            imageCanvas.SelectElement(joint);
            Check(AnchorReport().Contains(joint.Id) && AnchorReport().Contains(junctionId!) &&
                  AnchorReport().Contains("↔ Body") && AnchorReport().Contains(peer.Id),
                "The Inspector shows both layer anchors and their common junction");
            await Picture((FrameworkElement)Content,"anchor-links.png");
            peer.X+=3;
            imageCanvas.SelectElement(joint);
            Check(AnchorReport().Contains(L.Format("AdDiff",3d,0d)),"A separated peer with the same junction reports the document-space offset");
            peer.X-=3;
            peer.JunctionId=null;
            imageCanvas.SelectElement(joint);
            Check(AnchorReport().Contains(L.Get("AdMiss")) && !AnchorReport().Contains("↔ Body"),
                "A coincident peer with the link removed is reported as missing");
            peer.JunctionId=junctionId;
            var separate=splitArm.LayerOutline.Contours.SelectMany(c=>c.Vertices).First(v=>v.JunctionId==null);
            imageCanvas.SelectElements([joint,separate]);
            Check(AnchorReport().Contains(separate.Id) && AnchorReport().Contains(joint.Id) &&
                  AnchorReport().Contains(L.Get("AdNone")), "Multi-selection identifies unlinked anchors by ID");
            imageCanvas.BeginDrag(joint,"anchor");
            imageCanvas.MoveRegionPoint(destination);
            Check(Math.Abs(peer.X+splitBody.Left-oldJoint.X-7)<1e-8,"The neighboring crop follows a shared anchor during the drag");
            imageCanvas.CancelDrawing();
            Check(AnchorReport().Contains(splitArm.Id) && AnchorReport().Contains(L.Get("AdPick")) &&
                !AnchorReport().Contains(joint.Id),"Clearing the selection keeps the layer ID and hides anchor IDs");
            Check(joint.X+splitArm.Left==oldJoint.X && peer.X+splitBody.Left==oldJoint.X,
                "Canceling a shared anchor drag restores both outlines");
            imageCanvas.BeginDrag(joint,"anchor");
            imageCanvas.MoveRegionPoint(destination);
            imageCanvas.FinishRegionDrag();
            imageCanvas.ReleaseMouseCapture();
            await WaitFor(()=>!busy);
            splitArm=document!.Layers.Single(piece=>piece.Name=="Arm");
            splitBody=document.Layers.Single(piece=>piece.Name=="Body");
            Check(splitArm.Image!=originalArmImage && splitBody.Image!=originalBodyImage &&
                  splitBody.LayerOutline!.Contours.SelectMany(contour=>contour.Vertices)
                      .Single(vertex=>vertex.JunctionId==junctionId).X+splitBody.Left==oldJoint.X+7,
                "Committing a shared anchor drag rebuilds both cut images");
            Undo();
            Check(document!.Layers.Single(piece=>piece.Name=="Arm").Image==originalArmImage &&
                  document.Layers.Single(piece=>piece.Name=="Body").Image==originalBodyImage,
                "One undo restores both cuts before a shared anchor drag");
            splitArm=document.Layers.Single(piece=>piece.Name=="Arm");
            splitBody=document.Layers.Single(piece=>piece.Name=="Body");
            EditLayerOutline(splitArm);
            var activeLoop=splitArm.LayerOutline!.Contours.Single().Vertices;
            var startHandle=activeLoop.Single(v=>v.SeamId!=null);
            var otherLoop=splitBody.LayerOutline!.Contours.Single().Vertices;
            var otherStart=otherLoop.Single(v=>v.SeamId==startHandle.SeamId);
            var otherEnd=otherLoop[(otherLoop.IndexOf(otherStart)+1)%otherLoop.Count];
            var handle=new Point(startHandle.OutX,startHandle.OutY);
            var opposite=new Point(otherEnd.InX,otherEnd.InY);
            var freeControl=new Point(otherEnd.OutX,otherEnd.OutY);
            var change=new Vector(7.5,3.25);
            imageCanvas.BeginDrag(startHandle,"out");
            imageCanvas.MoveRegionPoint(handle+change);
            Check(new Point(otherEnd.InX,otherEnd.InY)==opposite+change &&
                  new Point(otherEnd.OutX,otherEnd.OutY)==freeControl,
                  "Dragging a shared outgoing guide moves only the reversed incoming guide before rendering");
            imageCanvas.CancelDrawing();
            Check(new Point(otherEnd.InX,otherEnd.InY)==opposite && new Point(startHandle.OutX,startHandle.OutY)==handle,
                "Cancel restores both tangent handles");
            EditLayerOutline(splitBody);
            imageCanvas.BeginDrag(otherEnd,"in");
            imageCanvas.MoveRegionPoint(opposite+change);
            imageCanvas.FinishRegionDrag();
            imageCanvas.ReleaseMouseCapture();
            await WaitFor(()=>!busy);
            splitArm=document!.Layers.Single(piece=>piece.Name=="Arm");
            splitBody=document.Layers.Single(piece=>piece.Name=="Body");
            var restoredGuide=splitArm.LayerOutline!.Contours.SelectMany(c=>c.Vertices).Single(v=>v.Id==startHandle.Id);
            Check(new Point(restoredGuide.OutX,restoredGuide.OutY)==handle+change &&
                splitArm.Image!=originalArmImage && splitBody.Image!=originalBodyImage,
                "Editing the reversed incoming guide rebuilds both pixel layers and keeps the outgoing tangent");
            Undo();
            splitArm=document!.Layers.Single(piece=>piece.Name=="Arm");
            splitBody=document.Layers.Single(piece=>piece.Name=="Body");
            EditLayerOutline(splitArm);
            var beforeCounts=new[]{splitArm,splitBody}.Select(l=>l.LayerOutline!.Contours.Sum(c=>c.Vertices.Count)).ToArray();
            imageCanvas.FitSelection(new Rect(20,14,20,20));
            Check(imageCanvas.StartVertexGesture(new Point(imageCanvas.ActualWidth/2,imageCanvas.ActualHeight/2),
                MouseButton.Left,2,ModifierKeys.None),"Double-clicking the shared cut inserts an anchor");
            await WaitFor(()=>!busy);
            var halves=document!.Layers.Where(l=>l.Name=="Arm" || l.Name=="Body").ToList();
            var newNode=imageCanvas.SelectedVertex?.JunctionId;
            Check(newNode!=null && halves.All(l=>l.LayerOutline!.Contours.SelectMany(c=>c.Vertices).Count(v=>v.JunctionId==newNode)==1)
                && halves.Select(l=>l.LayerOutline!.Contours.Sum(c=>c.Vertices.Count)).SequenceEqual(beforeCounts.Select(n=>n+1)),
                "Both outlines receive the inserted anchor and share its junction");
            Check(imageCanvas.DeleteRegionSelection(),"An inserted shared anchor can be dissolved");
            await WaitFor(()=>!busy);
            halves=document!.Layers.Where(l=>l.Name=="Arm" || l.Name=="Body").ToList();
            var bridges=halves.Select(l=>l.LayerOutline!.Contours.SelectMany(c=>c.Vertices)
                .Single(v=>v.SeamId!=null)).ToArray();
            Check(bridges[0].SeamId==bridges[1].SeamId && bridges[0].SeamReverse!=bridges[1].SeamReverse &&
                bridges[0].SeamId!.StartsWith("divide-") && halves.All(l=>l.LayerOutline!.Contours
                    .SelectMany(c=>c.Vertices).All(v=>v.JunctionId!=newNode)),
                "Deleting an interior anchor leaves one shared replacement edge on both crops");
            Undo();
            Check(document!.Layers.Where(l=>l.Name=="Arm" || l.Name=="Body").All(l=>l.LayerOutline!.Contours
                .SelectMany(c=>c.Vertices).Any(v=>v.JunctionId==newNode)),"Undo restores the inserted junction on both layers");
            Undo();
            splitArm=document!.Layers.Single(l=>l.Name=="Arm");
            splitBody=document.Layers.Single(l=>l.Name=="Body");
            EditLayerOutline(splitArm);
            // Legacy divides stored matching junctions without marking the connecting spans.
            foreach(var owner in new[]{splitArm,splitBody})
                foreach(var v in owner.LayerOutline!.Contours.SelectMany(c=>c.Vertices))v.SeamId=null;
            imageCanvas.SelectElement(splitArm.LayerOutline!.Contours.SelectMany(c=>c.Vertices).Single(v=>v.JunctionId==junctionId));
            Check(imageCanvas.DeleteRegionSelection(),"An endpoint on a legacy contact-only cut can be deleted");
            await WaitFor(()=>!busy);
            halves=document!.Layers.Where(l=>l.Name=="Arm" || l.Name=="Body").ToList();
            var replacements=halves.Select(l=>{
                var loop=l.LayerOutline!.Contours.Single().Vertices;
                var a=loop.Single(v=>v.SeamId!=null);var b=loop[(loop.IndexOf(a)+1)%loop.Count];
                var controls=new[]{new Point(a.X+l.Left,a.Y+l.Top),new Point(a.OutX+l.Left,a.OutY+l.Top),
                    new Point(b.InX+l.Left,b.InY+l.Top),new Point(b.X+l.Left,b.Y+l.Top)};
                return (a.SeamId,Controls:a.SeamReverse?controls.Reverse().ToArray():controls);
            }).ToArray();
            Check(replacements[0].SeamId==replacements[1].SeamId && replacements[0].Controls.Zip(replacements[1].Controls)
                .All(pair=>(pair.First-pair.Second).Length<1e-8) && halves.All(l=>l.LayerOutline!.Contours
                    .SelectMany(c=>c.Vertices).All(v=>v.JunctionId!=junctionId)),
                "Both owners reconnect to exactly the same cubic when a terminal junction is dissolved");
            Undo();
            var curveControls=PagePanel(curvesPage);
            var sensitivityControl = curveControls.Children.OfType<Slider>().Single();
            sensitivityControl.Value = 85;
            var recalculate = curveControls.Children.OfType<Button>().Single(b=>Equals(b.Content,L.Get("CsCalc")));
            Check(recalculate.IsEnabled,"A divided layer exposes curve sensitivity in the Inspector");
            recalculate.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await WaitFor(()=>!busy && document!.Layers.Any(l=>l.CurveSensitivity==85));
            Check(document!.Layers.Single(l=>l.CurveSensitivity==85).Name=="Arm","Inspector recalculation applies the sensitivity to the selected layer");
            void PickMode(string key)
            {
                var button=layerHeader.Children.OfType<WrapPanel>().SelectMany(p=>p.Children.OfType<RadioButton>())
                    .Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==L.Get(key));
                Check(button.Width==68 && button.Content is SheetIcon {Width:48, OpacityMask:ImageBrush {ImageSource:CroppedBitmap {PixelWidth:64}}},
                    $"The {L.Get(key)} mode uses a selection icon from the atlas");
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            PickMode("SelElm");
            Check(imageCanvas.EditDomain==RegionEditDomain.Elements,"Element mode is available in the working layer Inspector");
            imageCanvas.SelectAllElements();
            Check(imageCanvas.DeleteRegionSelection(),"An entire selected element can be removed from a divided layer");
            await WaitFor(()=>!busy);
            var emptyArm=document!.Layers.Single(piece=>piece.Name=="Arm");
            var emptyBitmap=new FormatConvertedBitmap(await ImageAssetCache.GetAsync(worker.Asset(emptyArm.Image)),PixelFormats.Bgra32,null,0);
            var emptyPixels=new byte[emptyBitmap.PixelWidth*emptyBitmap.PixelHeight*4];
            emptyBitmap.CopyPixels(emptyPixels,emptyBitmap.PixelWidth*4,0);
            Check(emptyArm.LayerOutline!.Contours.Count==0 && !emptyPixels.Where((_,i)=>i%4==3).Any(a=>a!=0),
                "Deleting the final element clears its rendered pixels");
            Undo();
            Check(document!.Layers.Single(piece=>piece.Name=="Arm").LayerOutline!.Contours.Count>0,"Undo restores the deleted element");
            PickMode("SelLop");
            Check(imageCanvas.EditDomain==RegionEditDomain.Loops,"Loop mode is available in the working layer Inspector");
            PickMode("SelAnc");
            var arm = document!.Layers.Single(piece => piece.Name == "Arm");
            Check(document.Layers.Count == 3 && document.Layers.Any(piece => piece.Id == layer.Id && !piece.Visible),
                "Divide keeps the original and creates two named working layers");
            var maskPixels = new byte[arm.Width * arm.Height];
            for (int y = 0; y < arm.Height; y++) Array.Fill(maskPixels, (byte)255, y * arm.Width, 12);
            var mask = BitmapSource.Create(arm.Width, arm.Height, 96, 96, PixelFormats.Gray8, null, maskPixels, arm.Width);
            var maskPng = new PngBitmapEncoder();
            maskPng.Frames.Add(BitmapFrame.Create(mask));
            var maskPath = Path.Combine(directory, "Hand.png");
            using (var stream = File.Create(maskPath)) maskPng.Save(stream);
            await DivideLayer(arm,"Hand","Upper arm",maskPath);
            Check(document!.Layers.Count == 5 && document.Layers.Any(piece => piece.Name == "Hand"),
                "A split piece can itself be split by an external PNG through the desktop worker");
            Undo();
            Check(document!.Layers.Count == 3 && document.Layers.Any(piece => piece.Id == arm.Id),
                "Undo restores the layer before the mask split");
            Redo();
            var hand = document!.Layers.Single(piece => piece.Name == "Hand");
            var handMenu = LayerRowMenu(hand);
            var newFolder = handMenu.Items.OfType<MenuItem>().Single(item =>
                L.InvariantText(item.Header.ToString()!) == "Move to new folder");
            newFolder.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(document.LayerFolders.Any(f=>f.Id==hand.FolderId && f.Name.StartsWith("New folder")),
                "The Layers row command creates a folder and moves the selected layer");
            var path = Path.Combine(directory, "figure.cuttr");
            await SaveTo(path);
            Check(saveSummary?.IsVisible==true && ((StackPanel)saveSummary.Content).Children.OfType<TextBox>().Single().Text==path,
                "Successful save shows a selectable full path");
            saveSummary!.Close();
            await OpenPath(path);
            Check(document!.Layers.Count == 5 && document.Layers.All(piece => piece.LayerOutline != null),
                "Reload restores the current layer stack and its outlines");
            Check(document.LayerFolders.Any(f=>f.IsInitialImages) && document.Layers.Any(piece => piece.FolderId == hand.FolderId),
                "The new folder and membership survive reload");
            var latent=document.Layers.Single(l=>l.Id==arm.Id);
            Check(latent.IsLatent && !imageCanvas.DisplayedItems.Any(i=>i.Id==latent.Id),
                "A divided parent survives reload and stays outside the normal composite");
            await SetSourceVisibility(latent,true);
            IsolateLayerRow(latent);
            await imageCanvas.WaitForImagesAsync();
            Check(!latent.Visible && imageCanvas.DisplayedItems.Single().Id==latent.Id,
                "Direct isolation reveals a latent parent without changing its visibility");
            IsolateLayerRow(latent);
            await imageCanvas.WaitForImagesAsync();
            Check(!imageCanvas.DisplayedItems.Any(i=>i.Id==latent.Id),"Leaving isolation hides the parent again");
            var testFolder=document.LayerFolders.Single(f=>f.Id==hand.FolderId);
            var overlay=new LayerEffect{Kind="ColorOverlay"};
            overlay.Set("colorHex","#FFFF00FF");
            await ChangeEffects(testFolder,()=>testFolder.Effects.Add(overlay));
            await WaitFor(()=>folderPixels.ContainsKey(testFolder.Id));
            await imageCanvas.WaitForImagesAsync();
            Check(folderPixels[testFolder.Id] is {} composite && imageCanvas.DisplayedItems.Any(i=>i.Path==worker.Asset(composite.Image)),
                "The folder FX render replaces its visible descendants with one canvas image");
            Undo();
            Check(document!.LayerFolders.Single(f=>f.Id==testFolder.Id).Effects.Count==0,"Undo restores the unfiltered folder");
            // Work on an independent editable contour to check exact anchor identities.
            var editCanvas=new ImageCanvas();
            var loop=new BezierContour();
            for(int i=0;i<8;i++)
            {
                double x=20+10*Math.Cos(i*Math.PI/4),y=20+10*Math.Sin(i*Math.PI/4);
                loop.Vertices.Add(new BezierVertex{X=x,Y=y,InX=x,InY=y,OutX=x,OutY=y});
            }
            var shape=new BezierRegion{Id="outline:test",LayerId=arm.Id,IsAlpha=true,Contours=[loop]};
            editCanvas.SetRegions([new RegionItem(shape,new Rect(0,0,64,48),worker.Asset(arm.Image))],true,true);
            editCanvas.SelectRegion(shape.Id);
            var pair=new[]{loop.Vertices[^1],loop.Vertices[0]};
            var midpoint=(pair[0].X+pair[1].X)/2;
            Check(editCanvas.MergeAnchors(pair) && loop.Vertices.Count==7 && pair[0].X==midpoint,"Merge two neighboring anchors across a loop closure");
            pair=[loop.Vertices[1],loop.Vertices[4]];
            Check(editCanvas.MergeAnchors(pair) && pair[0].WeldId!=null && pair[0].WeldId==pair[1].WeldId && pair[0].X==pair[1].X,
                "Two nonadjacent anchors share a position and retain both curve branches");
            editCanvas.SelectElement(pair[0]);
            Check(editCanvas.DeleteRegionSelection() && pair.All(v=>!loop.Vertices.Contains(v)),"Delete removes welded anchor incidences without inserting a replacement");
            BezierContour Box(double start,double end) => new() { Vertices =
                new[] { (start,start),(end,start),(end,end),(start,end) }.Select(p => new BezierVertex
                    { X=p.Item1,Y=p.Item2,InX=p.Item1,InY=p.Item2,OutX=p.Item1,OutY=p.Item2 }).ToList() };
            var shell=Box(0,100);var hole=Box(20,80);var island=Box(40,60);
            shape.Contours=[island,shell,hole];shape.HistoryRevision++;
            editCanvas.SetEditDomain(RegionEditDomain.Elements);
            editCanvas.PickContour(new Point(30,30));
            Check(!editCanvas.CanDeleteRegionSelection,"An empty hole cannot select the surrounding surface");
            editCanvas.PickContour(new Point(10,10));
            Check(editCanvas.DeleteRegionSelection() && shape.Contours.SequenceEqual([island]),
                "Deleting a surface removes its holes and preserves a nested island");
            shape.Contours=[shell,hole,island];shape.HistoryRevision++;
            editCanvas.SetEditDomain(RegionEditDomain.Loops);
            editCanvas.PickContour(new Point(20,50));
            Check(editCanvas.DeleteRegionSelection() && shape.Contours.SequenceEqual([shell,island]),
                "Picking a hole boundary in Loop mode deletes exactly that loop");
            editCanvas.SelectAllElements();
            Check(editCanvas.DeleteRegionSelection() && shape.Contours.Count==0,"All selected loops can be deleted");
            dirty=false; // Discard the temporary fixture changes before opening the example.
            await OpenPath(BedGamesExample);
            Check(document!.Layers.Select(piece => piece.Name).SequenceEqual(new[] { "bed games", "Body", "Head", "Hair" }) &&
                  document.LayerFolders.Any(folder => folder.Name == "Head" && folder.ParentFolderId != null) &&
                  document.Layers.All(piece => piece.LayerOutline != null),
                "Bed Games opens with the original artwork, Body, Head, and Hair in nested folders");
            var original = document.Layers[0];
            var body = document.Layers[1];
            Check(body.FolderId!=original.FolderId && body.VectorParentId==original.Id && body.VectorExclusion!=null,
                "Body is an editable subtraction under the Base folder");
            var hair = document.Layers.Single(layer=>layer.Name=="Hair");
            var head = document.Layers.Single(layer=>layer.Name=="Head");
            SourceLayer CurrentHead()=>document!.Layers.Single(layer=>layer.Name=="Head");
            SourceLayer CurrentHair()=>document!.Layers.Single(layer=>layer.Name=="Hair");
            Check(head.FillerOutline is { Contours.Count: 1 } && head.FillOccluderId == hair.Id,
                "Head carries a bald silhouette below the separate Hair layer");
            Check(hair.VectorParentId == head.Id && hair.VectorSource?.Image == head.VectorSource?.Image,
                "Hair depends on Head and shares the original image");
            RegionItem[] Outlines() => imageCanvas.DisplayedRegions.Where(item=>item.Region.IsLayerOutline).ToArray();
            Check(Outlines().Length==4 && Outlines().All(imageCanvas.ShowsRegionAnchors),
                "Bed Games opens with the vertices of all visible layer outlines and fillers");
            EditLayerOutline(head);
            var headFamily=PagePanel(familyPage);
            var familyArt=headFamily.Children.OfType<Button>().Select(b=>((DockPanel)b.Content).Children.OfType<Image>().Single()).ToArray();
            await WaitFor(()=>familyArt.All(image=>image.Source!=null));
            await Picture((FrameworkElement)inspectorTab.Content,"inspector-family.png");
            var childCard=headFamily.Children.OfType<Button>().Single(b=>Equals(b.ToolTip,hair.Name));
            childCard.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(selectedLayerId==hair.Id && layerPages.SelectedItem==familyPage,"Family thumbnails navigate to their layer");
            EditLayerOutline(head);
            inspectorFillerButton!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(imageCanvas.ActiveRegionId==head.FillerOutline!.Id,"The Inspector shortcut edits the filler");
            inspectorOutlineButton!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var displayed=Outlines();
            Check(displayed.Single(item=>imageCanvas.RegionOpacity(item)==1).Region==head.LayerOutline &&
                  displayed.Where(item=>item.Region!=head.LayerOutline).All(item=>imageCanvas.RegionOpacity(item)==.30),
                "The active cut is fully opaque and the other curves and vertices are at 30 percent");
            var bodyVertex = body.LayerOutline!.Contours[0].Vertices[0];
            imageCanvas.FitSelection(new Rect(body.Left+bodyVertex.X-30,body.Top+bodyVertex.Y-30,60,60));
            var center = new Point(imageCanvas.ActualWidth/2,imageCanvas.ActualHeight/2);
            var startBox = center-new Vector(10,10);
            var endBox = center+new Vector(10,10);
            imageCanvas.StartVertexGesture(startBox,MouseButton.Left,1,ModifierKeys.Shift);
            imageCanvas.EndVertexGesture(endBox,MouseButton.Left);
            Check(imageCanvas.ActiveRegionId==body.LayerOutline.Id && selectedLayerId==body.Id &&
                  imageCanvas.SelectedVertices.Count>0,
                "A marquee over inactive Body points activates Body and selects its vertices");
            imageCanvas.SetEditDomain(RegionEditDomain.Curves);
            Check(Outlines().All(imageCanvas.ShowsRegionAnchors),
                "All layer vertices stay visible in Curves mode");
            await EditFillerOutline(head);
            var procedural=PagePanel(fillerPage);
            Check(procedural.Children.OfType<Slider>().Count()==3,
                "The Inspector exposes procedural sampling, inset and distance blur");
            Check(Outlines().Single(item=>imageCanvas.RegionOpacity(item)==1).Region==head.FillerOutline &&
                  Outlines().Any(item=>item.Region==head.LayerOutline && imageCanvas.RegionOpacity(item)==.30),
                "Edit filler highlights the scalp curve while retaining the cut outline at 30 percent");
            Check(inspectorFillerButton?.IsChecked==true,"Editing a filler from the layer actions selects its Inspector icon");
            layerPages.SelectedItem=debugPage;
            var filler = head.FillerOutline!;
            var verts = filler.Contours.Single().Vertices;
            var nearest=verts[0];
            imageCanvas.FitSelection(new Rect(head.Left+nearest.X-30,head.Top+nearest.Y-30,60,60));
            var near=new Point(imageCanvas.ActualWidth/2+6,imageCanvas.ActualHeight/2);
            int beforeClick=verts.Count;
            imageCanvas.StartVertexGesture(near,MouseButton.Left,2,ModifierKeys.None);
            imageCanvas.EndVertexGesture(near,MouseButton.Left);
            Check(imageCanvas.SelectedVertex==nearest && verts.Count==beforeClick,
                "A repeated click near a filler anchor selects it without inserting a point");
            Check(AnchorReport().Contains(nearest.Id) && AnchorReport().Contains(L.Get("AdIndp")) &&
                  !AnchorReport().Contains("↔"), "A filler anchor is reported as independent of outline links");
            if(Environment.GetCommandLineArgs().Contains("--inspector-only"))
            {
                var reportTools=((DockPanel)((ScrollViewer)debugPage.Content).Content).Children.OfType<WrapPanel>().Single();
                Check(reportTools.Children.OfType<Button>().Single(b=>Equals(b.Content,L.Get("RCur06"))).IsEnabled,
                    "Debug enables the anchor delete action for the current filler selection");
                Check(App.UiErrorCount==0,"The layer Inspector completes its workflow without dispatcher errors");
                File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
                Application.Current.Shutdown();return;
            }
            imageCanvas.FitSelection(new Rect(head.Left,head.Top,head.Width,head.Height));
            Point At(double x, double y) => new(
                imageCanvas.ActualWidth/2 + (head.Left+x-imageCanvas.ViewCenter.X)*imageCanvas.Zoom,
                imageCanvas.ActualHeight/2 + (head.Top+y-imageCanvas.ViewCenter.Y)*imageCanvas.Zoom);
            var upperLeft = At(verts.Min(v=>v.X)-20, verts.Min(v=>v.Y)-20);
            var lowerRight = At(verts.Max(v=>v.X)+20, verts.Min(v=>v.Y)+280);
            imageCanvas.StartVertexGesture(upperLeft,MouseButton.Left,1,ModifierKeys.None);
            imageCanvas.UpdateVertexGesture(lowerRight);
            imageCanvas.EndVertexGesture(lowerRight,MouseButton.Left);
            var picked=imageCanvas.SelectedVertices.ToDictionary(v=>v.Id,v=>(Vertex:v,X:v.X,OutX:v.OutX));
            Check(picked.Count>=2 && picked.Count<verts.Count, "Left-drag selects multiple vertices inside the box");

            var beforeDragImage=head.Image;
            var beforeDragLeft=head.Left;
            var firstRender=new TaskCompletionSource<Document>(TaskCreationOptions.RunContinuationsAsynchronously);
            Document? firstRequest=null;
            int calls=0;
            CalculationRequestOverride=(operation,request,token)=>
            {
                if(calls++==0){firstRequest=request;return firstRender.Task.WaitAsync(token);}
                return worker.Send<Document>(operation,request,token:token,options:new{layerId=head.Id});
            };
            var grabbed=imageCanvas.SelectedVertex!;
            void BeginGroupDrag(double distance, MouseButton button)
            {
                var start=At(grabbed.X,grabbed.Y);
                var end=start+new Vector(distance*imageCanvas.Zoom,0);
                imageCanvas.StartVertexGesture(start,button,1,ModifierKeys.None);
                imageCanvas.UpdateVertexGesture(end);
                imageCanvas.EndVertexGesture(end,button);
            }
            BeginGroupDrag(16, MouseButton.Left);
            await WaitFor(()=>firstRequest!=null);
            Check(picked.Values.All(p=>Math.Abs(p.Vertex.X-p.X-16)<1e-6 && Math.Abs(p.Vertex.OutX-p.OutX-16)<1e-6),
                "Left-drag moves every selected anchor and its handles");
            var viewCenter=imageCanvas.ViewCenter;
            imageCanvas.PanBy(20,15);
            Check(busy && imageCanvas.IsEnabled && imageCanvas.ViewCenter!=viewCenter &&
                imageCanvas.DisplayedRegions.Any(item=>ReferenceEquals(item.Region,filler)) && head.Image==CurrentHead().Image,
                "Panning and the edited Bézier overlay stay available while pixels are pending");
            BeginGroupDrag(17, MouseButton.Right);
            Check(picked.Values.All(p=>Math.Abs(p.Vertex.X-p.X-33)<1e-6),"Another right-drag edits the live selection during recalculation");
            firstRender.SetResult(firstRequest!);
            await WaitFor(()=>!busy);
            CalculationRequestOverride=null;
            var rebuiltHead=CurrentHead();
            var moved=rebuiltHead.FillerOutline!.Contours.Single().Vertices.Where(v=>picked.ContainsKey(v.Id)).ToList();
            Check(calls==2 && rebuiltHead.Image!=beforeDragImage && moved.Count==picked.Count &&
                moved.All(v=>Math.Abs(v.X+rebuiltHead.Left-picked[v.Id].X-beforeDragLeft-33)<1e-6) &&
                imageCanvas.SelectedVertices.Count==picked.Count && imageCanvas.ViewCenter!=viewCenter,
                "A stale result cannot replace newer vertices, selection, or camera position");

            int beforeDelete=rebuiltHead.FillerOutline.Contours.Single().Vertices.Count;
            Check(imageCanvas.CanDeleteRegionSelection && imageCanvas.DeleteRegionSelection(),"Delete removes the current anchor selection");
            await WaitFor(()=>!busy);
            Check(CurrentHead().FillerOutline!.Contours.Single().Vertices.Count==beforeDelete-picked.Count,
                "The Delete button removes every selected vertex and renders the new filler");

            hair=CurrentHair();
            head=CurrentHead();
            string hairPixels = hair.Image;
            EditLayerOutline(hair);
            var point = hair.LayerOutline!.Contours[0].Vertices[0];
            imageCanvas.BeginDrag(point, "anchor");
            imageCanvas.MoveRegionPoint(new Point(point.X + 15, point.Y + 15));
            imageCanvas.FinishRegionDrag();
            await WaitFor(()=>!busy);
            Check(!busy && CurrentHair().Image != hairPixels && CurrentHead().Image != head.Image,
                "Editing the Hair outline rebuilds Hair and its parent's scalp underpaint");
            string effectsFolder=Path.Combine(App.Root,"artifacts","effects");
            string reconstructedFile=Path.Combine(effectsFolder,"Bed Games - editable reconstruction.cuttr");
            if(File.Exists(reconstructedFile))
            {
                dirty=false; // Leave the example edits in this test session.
                await OpenPath(reconstructedFile);
                var editedHead=CurrentHead();
                var patch=editedHead.Reconstructions.Single();
                var fx=patch.Effects.Single();
                IsolateLayerRow(editedHead);EditWorkspaceShape(editedHead,fx.Shape!);
                imageCanvas.FitSelection(new Rect(editedHead.Left,editedHead.Top,editedHead.Width,editedHead.Height));
                var row=layerList.Items.OfType<ListBoxItem>().Single(i=>i.Tag==patch);
                layerList.ScrollIntoView(row);
                Check(imageCanvas.ActiveRegionId==fx.Shape!.Id && layerList.Items.OfType<ListBoxItem>().Any(i=>i.Tag==fx),
                    "The attached reconstruction row exposes its independent editable mask and compound effect");
                await Picture((FrameworkElement)Content,"head-mask.png");
                InspectReconstruction(patch,fx);
                Check(inspector.Children.OfType<LayerEffectPanel>().Any(),"Reconstruction settings appear in the single Inspector");
                await preparedPreview!;
                var panel=inspector.Children.OfType<LayerEffectPanel>().Single();
                var groups=panel.Children.OfType<Expander>().ToDictionary(e=>(string)e.Header);
                Check(groups.Count==5 && groups.Values.All(e=>!e.IsExpanded),"All five settings sections start collapsed");
                var compare=inspector.Children.OfType<CheckBox>().Single(b=>Equals(b.Content,"Show effects"));
                Check(compare.IsChecked==true,"Show effects starts enabled");
                var savedFx=Json.Encode(fx);var savedImage=editedHead.Image;
                await SetComparison(true,editedHead,patch,fx);
                Check(beforeImages?.Layers[editedHead.Id]!=savedImage && Json.Encode(fx)==savedFx && editedHead.Image==savedImage,
                    "Before view uses disposable rendered pixels and preserves the effect and saved image");
                await SetComparison(false,editedHead,patch,fx);
                foreach(var fold in groups.Values)fold.IsExpanded=true;
                UpdateLayout();
                var sliders=WalkControls(panel).OfType<Slider>().ToList();
                if(sliders.Count==0){UpdateLayout();sliders=WalkControls(panel).OfType<Slider>().ToList();}
                var oldImage=editedHead.Image;
                sliders[2].Value=11;sliders[2].Value=17;sliders[3].Value=10;
                await WaitFor(()=>imageCanvas.HasDraftPixels || latestPixels.IsCompleted);
                Check(imageCanvas.HasDraftPixels,"A low-resolution reconstruction frame is displayed before the final render");
                sliders[2].Value=6;
                await FlushReconstruction();
                Check(editedHead.Image!=oldImage && fx.Get("brightness",0)==6 && fx.Get("contrast",0)==10,"Latest slider values win in full-resolution render");
                if(!patch.ShowLattice)TogglePatchOverlay(editedHead,patch,fx,"lattice");
                Check(imageCanvas.HasLattice,"The reconstruction row enables main-canvas FFD handles");
                var warp=new ReconstructionLattice(fx);
                warp.Move(4,new Vector(.025,-.03));
                var oldCenter=warp.Handle(4);
                var warpData=fx.Get("latticeField",Array.Empty<double>());
                var columns=WalkControls(inspector).OfType<ComboBox>().Single(c=>System.Windows.Automation.AutomationProperties.GetName(c)=="Columns");
                columns.SelectedItem=7;UpdateLayout();
                var rows=WalkControls(inspector).OfType<ComboBox>().Single(c=>System.Windows.Automation.AutomationProperties.GetName(c)=="Rows");
                rows.SelectedItem=5;
                warp=new ReconstructionLattice(fx);
                Check(warp.Columns==7 && warp.Rows==5 && warp.Handle(17)==oldCenter && warpData.SequenceEqual(fx.Get("latticeField",Array.Empty<double>())),
                    "Changing the handle grid preserves a nonzero deformation exactly");
                ScheduleReconstruction(editedHead,patch,fx);await FlushReconstruction();
                var latticeProject=Path.Combine(directory,"lattice.cuttr");
                await worker.Send<System.Text.Json.JsonElement>("save",document,latticeProject);
                var reopened=await worker.Send<Document>("load_workspace",path:latticeProject);
                var restored=new ReconstructionLattice(reopened.Layers.Single(l=>l.Id==editedHead.Id).Reconstructions.Single().Effects.Single());
                Check(restored.Columns==7 && restored.Rows==5 && restored.Handle(17)==oldCenter,"A saved project restores the grid and deformation");
                foreach(var fold in inspector.Children.OfType<LayerEffectPanel>().Single().Children.OfType<Expander>())
                    fold.IsExpanded=(string)fold.Header=="Lattice";
                await Picture((FrameworkElement)Content,"reconstruction-inspector.png");
                TogglePatchOverlay(editedHead,patch,fx,"lattice");
                ToggleLayerOverlay(editedHead,false);
                Check(!imageCanvas.DisplayedRegions.Any(i=>i.Region==editedHead.LayerOutline && imageCanvas.ShowsRegionAnchors(i)),"Anchor visibility is per layer");
                ToggleLayerOverlay(editedHead,false);
                SetMode("Output");
                Check(isolate.IsChecked!=true && imageCanvas.DisplayedRegions.Count==0 && !layerList.Items.OfType<ListBoxItem>().Any(i=>i.Tag is LayerEffect or ReconstructionAttachment or SourceLayer {IsLatent:true}),"Output layers list contains merged artwork and omits latent layers and effect rows");
                await Picture((FrameworkElement)Content,"output-layers.png");
                SetMode("Source");EditPatchShape(editedHead,patch,fx);
                var headShape=Json.Encode(editedHead.LayerOutline!.Contours);
                var beforeMaskEdit=editedHead.Image;
                var vertex=fx.Shape.Contours.First(c=>c.Vertices.Count>3).Vertices[0];
                imageCanvas.BeginDrag(vertex,"anchor");imageCanvas.MoveRegionPoint(new Point(vertex.X+6,vertex.Y+3));imageCanvas.FinishRegionDrag();
                // This edit includes a full-resolution warp, bilateral blur and all dependents.
                await WaitFor(()=>!busy, 150);
                Check(CurrentHead().Image!=beforeMaskEdit && Json.Encode(CurrentHead().LayerOutline!.Contours)==headShape,
                    "Moving a reconstruction anchor regenerates pixels independently of the Head outline");
            }
            if (Environment.GetEnvironmentVariable("CUTTR_TEST_GOBLIN_JUNCTION") is {Length:>0} goblinProject)
            {
                dirty=false;
                await OpenPath(goblinProject);
                var testBody=document!.Layers.Single(l=>l.Name=="Body");
                var testHead=document.Layers.Single(l=>l.Name=="Head");
                var originalImages=new[]{testBody.Image,testHead.Image};
                var old=testBody.LayerOutline!.Contours.SelectMany(c=>c.Vertices)
                    .Single(v=>v.Id=="ec8a6d786984479ba60b276df1ca1204");
                var oldNode=old.JunctionId!;
                EditLayerOutline(testBody);
                imageCanvas.FitSelection(new Rect(3730,1260,420,310));
                imageCanvas.SelectElement(old);
                await imageCanvas.WaitForImagesAsync();
                await Picture(imageCanvas,"goblin-junction-before.png");
                Check(imageCanvas.DeleteRegionSelection(),"Delete acts on the reported Body anchor in Goblin Girl");
                await WaitFor(()=>!busy,150);
                var after=new[]{document!.Layers.Single(l=>l.Name=="Body"),document.Layers.Single(l=>l.Name=="Head")};
                var spans=after.Select(l=>l.LayerOutline!.Contours.SelectMany(c=>c.Vertices.Select((a,i)=>
                    (a,b:c.Vertices[(i+1)%c.Vertices.Count]))).Where(e=>e.a.SeamId!=null)
                    .ToDictionary(e=>e.a.SeamId!,e=>{
                        var points=new[]{new Point(e.a.X+l.Left,e.a.Y+l.Top),new Point(e.a.OutX+l.Left,e.a.OutY+l.Top),
                            new Point(e.b.InX+l.Left,e.b.InY+l.Top),new Point(e.b.X+l.Left,e.b.Y+l.Top)};
                        return e.a.SeamReverse ? points.Reverse().ToArray() : points;
                    })).ToArray();
                Check(after.All(l=>l.LayerOutline!.Contours.SelectMany(c=>c.Vertices).All(v=>v.JunctionId!=oldNode))
                    && after.Select((l,i)=>l.Image!=originalImages[i]).All(changed=>changed)
                    && spans[0].Any(k=>k.Value.Any(p=>(p-new Point(3922,1459)).Length<1e-6)
                        && spans[1].TryGetValue(k.Key,out var other) && k.Value.Zip(other).All(pair=>(pair.First-pair.Second).Length<1e-8)),
                    "The two Goblin Girl pixel layers rebuild with the same cubic at the former hair-tip junction");
                await imageCanvas.WaitForImagesAsync();
                await Picture(imageCanvas,"goblin-junction-after.png");
                Undo();
                Check(document.Layers.Where(l=>l.Name=="Head" || l.Name=="Body").All(l=>
                    l.LayerOutline!.Contours.SelectMany(c=>c.Vertices).Any(v=>v.JunctionId==oldNode)),
                    "Undo restores both sides of the reported Goblin Girl junction");
            }
            Check(App.UiErrorCount==0,"The editor completes the workflow without dispatcher errors");
            File.WriteAllText(report, Json.Encode(new { status = "passed", checks }));
            Application.Current.Shutdown();
        }
        catch (Exception error)
        {
            File.WriteAllText(report, Json.Encode(new { status = "failed", checks, error = error.ToString() }));
            Application.Current.Shutdown(1);
        }
    }
}
