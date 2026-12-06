using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Input;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunOutlineTest()
    {
        var directory=Path.Combine(App.Artifacts, "ui-outline");Directory.CreateDirectory(directory);
        var checks=new List<string>();
        void Check(bool value,string label){if(!value)throw new InvalidOperationException(label);checks.Add(label);}
        IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var nested in Descendants(child))yield return nested;}
        }
        async Task CheckExportPopupEscape(FrameworkElement target,string label)
        {
            exportSettingsPopup.IsOpen=true;await Dispatcher.Yield(DispatcherPriority.Render);
            target.Focus();
            var source=PresentationSource.FromVisual(target)??throw new InvalidOperationException("Export popup has no presentation source.");
            var keyEvent=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Escape)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent};
            target.RaiseEvent(keyEvent);await Dispatcher.Yield(DispatcherPriority.Input);
            Check(keyEvent.Handled && !exportSettingsPopup.IsOpen && exportSettingsButton.IsKeyboardFocused,label);
        }
        try
        {
            var cleanupDestination=Path.Combine(directory,"cleanup-owner.psd");
            var ownedToken=Guid.NewGuid().ToString("N");var foreignToken=Guid.NewGuid().ToString("N");
            var ownedTemporary=cleanupDestination+"."+ownedToken+".tmp";var foreignTemporary=cleanupDestination+"."+foreignToken+".tmp";
            File.WriteAllText(cleanupDestination,"destination");File.WriteAllText(ownedTemporary,"owned");File.WriteAllText(foreignTemporary,"foreign");
            WorkerClient.CleanupInterruptedOutput("export",cleanupDestination,ownedToken);
            Check(!File.Exists(ownedTemporary) && File.Exists(foreignTemporary) && File.ReadAllText(cleanupDestination)=="destination","Interrupted export cleanup deletes only its request-owned temporary file");
            File.Delete(foreignTemporary);
            Check(!maskOutline.IsEnabled && !maskFeather.IsEnabled && !artifactThreshold.IsEnabled,"Mask controls disabled without a project");
            Check(!exportWithMask.IsEnabled && !maskRing.IsEnabled,"Export settings are disabled without a project");
            var root=(Grid)Content;
            Check(root.RowDefinitions[1].Height.Value==48,"Region settings no longer reserve a lower toolbar row");
            Check(regionAcquisitionPopup.PlacementTarget==regionAcquisitionButton && Equals(regionAcquisitionButton.Content,"\uE8FD"),"Region settings use the list glyph beside Layers");
            Check(exportSettingsPopup.PlacementTarget==exportSettingsButton,"Export settings are beside the region settings");
            Check(regionOutline.Text=="6","Region settings show the default 6 px preference");
            regionOutline.Text="7";Check(Preferences.Current.RegionOutline==7,"Region settings update the shared preference");
            regionOutline.Text="99";Check(Preferences.Current.RegionOutline==7 && regionOutlineValidation.Visibility==Visibility.Visible,"Invalid region outlines keep the last preference and show validation");
            regionOutline.Text="6";Check(Preferences.Current.RegionOutline==6 && regionOutlineValidation.Visibility==Visibility.Collapsed,"A valid region outline clears validation");
            await OpenPath(Path.Combine(directory,"fixture.cuttr"));
            SetMode("Output");await EnsureOutput();
            Check(document!.ExportWithMask && document.MaskRing==100 && exportWithMask.IsChecked==true && maskRing.IsEnabled,"Legacy projects default to editable masks with a 100 px ring");
            bool staleBeforeExportSettings=document.OutputStale;
            maskRing.Text="200";Check(document.MaskRing==200 && document.OutputStale==staleBeforeExportSettings,"Mask ring is a project edit without invalidating output geometry");
            maskRing.Text="99";Check(document.MaskRing==200 && maskRingValidation.Visibility==Visibility.Visible && !saveButton.IsEnabled && !exportButton.IsEnabled,"Invalid mask ring text keeps the last value and blocks save and export");
            exportWithMask.IsChecked=false;exportWithMask.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(!document.ExportWithMask && document.MaskRing==200 && !maskRing.IsEnabled && maskRingValidation.Visibility==Visibility.Collapsed && saveButton.IsEnabled,"Baked export ignores pending invalid ring text and retains the last valid ring");
            Undo();Check(document!.ExportWithMask && document.MaskRing==200 && exportWithMask.IsChecked==true && maskRing.Text=="200","Undo restores editable-mask settings");
            Redo();Check(!document!.ExportWithMask && document.MaskRing==200 && exportWithMask.IsChecked==false && !maskRing.IsEnabled,"Redo restores baked export settings");
            Undo();Check(document!.ExportWithMask && document.MaskRing==200,"Editable-mask settings can be restored after redo");
            Check(outlinedPreview.IsChecked==true && OutlinePreviewReady,"Output automatically prepares outlines");
            Check(!Descendants(this).OfType<Button>().Any(b=>Convert.ToString(b.Content)?.Contains("Process")==true),"Process button is removed");
            Check(maskOutline.IsEnabled && maskOutline.Text=="0" && maskFeather.Text=="0","Legacy projects start with zero outline and feather");
            maskOutline.Text="1.25";maskFeather.Text="0.75";
            Check(document!.MaskOutline==1.25 && document.MaskFeather==.75 && dirty && !document.OutputStale && !exportButton.IsEnabled,"Decimal defaults wait for a canvas click without invalidating segmentation");
            var first=document.Outputs.First();
            layerList.SelectedItem=layerList.Items.OfType<ListBoxItem>().Single(i=>i.Tag is CutLayer cut && cut.Id==first.Id);
            Check(maskOverride.IsEnabled,"Selecting an output cut enables per-part settings");
            maskOverride.IsChecked=true;maskOverride.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            maskOutline.Text="2.5";maskFeather.Text="0.5";
            Check(document.MaskAdjustments.Count==1 && document.MaskAdjustments[0].MaskOutline==2.5 && document.MaskOutline==1.25,"Override affects only the selected part");
            var culture=CultureInfo.CurrentCulture;
            try {CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("pl-PL");maskOutline.Text="2,75";Check(document.MaskAdjustments[0].MaskOutline==2.75,"Locale decimal commas are accepted");}
            finally {CultureInfo.CurrentCulture=culture;}
            maskOutline.Text="NaN";
            Check(!exportButton.IsEnabled && !saveButton.IsEnabled && document.MaskAdjustments[0].MaskOutline==2.75,"Invalid input blocks saving/export and preserves the last valid value");
            maskOutline.Text="2.75";
            maskOverride.IsChecked=false;maskOverride.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(document.MaskAdjustments.Count==0 && TryRadius(maskOutline.Text,out var radius) && radius==1.25,"Disabling override restores defaults");
            Undo();Check(document.MaskAdjustments.Count==1 && document.MaskAdjustments[0].MaskOutline==2.75,"Undo restores a removed override");
            await SaveTo(Path.Combine(directory,"settings.cuttr"));
            await OpenPath(Path.Combine(directory,"settings.cuttr"));
            Check(document!.MaskOutline==1.25 && document.MaskFeather==.75 && document.MaskAdjustments.Single().MaskOutline==2.75,"Portable project retains global and per-part floats");
            Check(document.ExportWithMask && document.MaskRing==200,"Portable project retains editable-mask settings and valid ring values");
            var exportDirectory=Path.Combine(directory,"export-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(exportDirectory);
            await ExportTo(Path.Combine(exportDirectory,"parts.psd"));
            Check(File.Exists(Path.Combine(exportDirectory,"parts.psd")) && Directory.GetFiles(exportDirectory).Length==1,"UI export writes only one outlined PSD through the worker");
            Check(!document.OutputStale && document.MaskAdjustments.Count==1,"Outlined export leaves the segmented document intact");
            await EnsureOutput();
            var separated=Json.Encode(document.Outputs.Select(c=>c.Image));
            outlinedPreview.IsChecked=true;outlinedPreview.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            async Task WaitForPreview()
            {
                var timeout=DateTime.UtcNow.AddSeconds(20);
                while((!OutlinePreviewReady || busy) && DateTime.UtcNow<timeout)await Task.Delay(50);
                Check(OutlinePreviewReady && !busy,"Outlined preview refresh completes automatically");
                await imageCanvas.WaitForImagesAsync();
            }
            await WaitForPreview();
            Check(Json.Encode(document.Outputs.Select(c=>c.Image))==separated,"Preview never replaces the separated document or export source");
            Check(imageCanvas.DisplayedItems.Count==document.Outputs.Count && imageCanvas.DisplayedItems.All(i=>i.Path.Contains("outlined-cuts")),"Output canvas displays the outlined images");
            var previewCut=document.Outputs.First();
            SelectLayerRow(document.Layers.Single(l=>l.Id==previewCut.LayerId));RefreshList();UpdatePreview();await imageCanvas.WaitForImagesAsync();
            Check(imageCanvas.SelectionOutlineCount==0,"Selecting an Output parent does not outline all of its visible cuts");
            SelectOutputFromCanvas(previewCut.Id);await imageCanvas.WaitForImagesAsync();
            Check(selectedOutputId==previewCut.Id && imageCanvas.SelectionOutlineCount==1 &&
                layerList.SelectedItem is ListBoxItem{Tag:CutLayer selected} && selected.Id==previewCut.Id,
                "Selecting an Output cut from the canvas selects its row and outlines only that cut");
            isolate.IsChecked=true;UpdatePreview();
            Check(imageCanvas.DisplayedItems.Count==1 && imageCanvas.DisplayedItems[0].Path==worker.Asset(outlinedCuts[previewCut.Id].Image!),"Isolation shows the selected outlined part");
            var expanded=outlinedCuts[previewCut.Id];
            Check(SelectedLayerBounds().Single()==new Rect(expanded.Left,expanded.Top,expanded.Width,expanded.Height),"Selection bounds follow the expanded part");
            showMask=true;UpdatePreview();await imageCanvas.WaitForImagesAsync();
            Check(imageCanvas.DisplayedItems.Single().Path==worker.Asset(expanded.Mask!) && viewTitle.Text.StartsWith("Outlined mask"),"Mask inspection shows the expanded feathered mask");
            showMask=false;
            var previousKey=outlinedKey;maskOutline.Text="4.5";
            Check(!OutlinePreviewReady && imageCanvas.DisplayedItems.Count==1,"Editing outline keeps the last built preview visible");
            await Task.Delay(700);
            Check(outlinedKey==previousKey && !busy,"Typing pause does not rebuild output");
            void ClickCanvas()=>imageCanvas.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=Mouse.PreviewMouseDownEvent});
            ClickCanvas();await WaitForPreview();Check(outlinedKey!=previousKey,"Per-part setting edits regenerate the visible preview");
            maskFeather.Text="NaN";
            Check(!OutlinePreviewReady && !exportButton.IsEnabled,"Invalid input cannot be committed or exported");
            maskFeather.Text="0.75";ClickCanvas();await WaitForPreview();
            var cachedKey=outlinedKey;
            isolate.IsChecked=false;previewCut.Visible=false;UpdatePreview();
            Check(imageCanvas.DisplayedItems.Count==document.Outputs.Count-1 && outlinedKey==cachedKey,"Visibility uses the current document without regenerating pixels");
            previewCut.Visible=true;
            outlinedPreview.IsChecked=false;outlinedPreview.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));await imageCanvas.WaitForImagesAsync();
            Check(imageCanvas.DisplayedItems.All(i=>!i.Path.Contains("outlined-cuts")),"Unchecking preview restores normal separated images");
            outlinedPreview.IsChecked=true;outlinedPreview.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(OutlinePreviewReady && outlinedKey==cachedKey,"Comparison toggle reuses the current outlined preview");
            SetMode("Source");await imageCanvas.WaitForImagesAsync();Check(imageCanvas.DisplayedItems.All(i=>!i.Path.Contains("outlined-cuts")),"Source view always shows original images");
            SetMode("Output");await imageCanvas.WaitForImagesAsync();Check(imageCanvas.DisplayedItems.All(i=>i.Path.Contains("outlined-cuts")),"Output restores the outlined view after switching tabs");
            document.OutputStale=true;UpdateControls();
            Check(!exportButton.IsEnabled,"Changed regions block stale export until the next canvas click");
            document.OutputStale=false;UpdateControls();
            var beforeProcessKey=outlinedKey;
            await ProcessDocument();await WaitForPreview();
            Check(outlinedKey==beforeProcessKey && document!.Metrics?.Generated==0 && document.Metrics.RebuiltLayers==0,"Unchanged output reuses hashed layers and outlines");
            Check(artifactThreshold.Text=="100","Legacy projects use the default cleanup threshold");
            Check(minIslandAlpha.Text=="4","Legacy projects get the default 4% island alpha floor");
            Check(capHoles.IsChecked==false,"Legacy projects keep region holes by default");
            capHoles.IsChecked=true;capHoles.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(document!.CapHoles && document.OutputStale,"Cap holes is a persisted acquisition edit");
            Undo();Check(!document!.CapHoles && capHoles.IsChecked==false,"Undo restores uncapped region holes");
            minIslandAlpha.Text="1.5";
            Check(!saveButton.IsEnabled && !exportButton.IsEnabled && document!.MinIslandAlpha==4,"Invalid island alpha blocks commands without changing the saved value");
            minIslandAlpha.Text="12";
            Check(document!.MinIslandAlpha==12 && document.OutputStale,"Island alpha edits wait for a canvas click");
            Undo();Check(document!.MinIslandAlpha==4 && minIslandAlpha.Text=="4","Undo restores the island alpha floor");
            minIslandAlpha.Text="4";
            artifactThreshold.Text="1.5";
            Check(!saveButton.IsEnabled && !exportButton.IsEnabled && document!.ArtifactThreshold==100,"Invalid cleanup area blocks commands without changing the saved value");
            artifactThreshold.Text="20";
            Check(document!.ArtifactThreshold==20 && document.OutputStale && !exportButton.IsEnabled,"Cleanup edits wait for a canvas click");
            Undo();Check(document!.ArtifactThreshold==100 && artifactThreshold.Text=="100","Undo restores cleanup threshold");
            Redo();Check(document!.ArtifactThreshold==20 && artifactThreshold.Text=="20","Redo restores cleanup threshold");
            artifactThreshold.Text="1000000";await ProcessDocument();
            var cleanupMetrics=document!.Metrics!;
            Check(document.Outputs.Count==0 && cleanupMetrics.RejectedPixels>0 && !exportButton.IsEnabled,"Cleanup removes source artifacts before SAM and empty export is disabled");
            SetMode("Source");selectedLayerId=document.Layers.First(l=>l.HasPixels).Id;
            regionToggle.IsChecked=true;isolate.IsChecked=true;UpdatePreview();FitSelection();
            await WaitForPreview();await Dispatcher.Yield(DispatcherPriority.Render);
            Check(imageCanvas.DisplayedRegions.Any(r=>r.Region.IsRejected && r.Region.IsAlpha),"Rejected areas are visible as read-only source diagnostics");
            var rejectedBitmap=new RenderTargetBitmap((int)imageCanvas.ActualWidth,(int)imageCanvas.ActualHeight,96,96,PixelFormats.Pbgra32);
            rejectedBitmap.Render(imageCanvas);
            var rejectedBytes=new byte[rejectedBitmap.PixelWidth*rejectedBitmap.PixelHeight*4];
            rejectedBitmap.CopyPixels(rejectedBytes,rejectedBitmap.PixelWidth*4,0);
            Check(Enumerable.Range(0,rejectedBytes.Length/4).Any(i=>rejectedBytes[i*4+2]>180 && rejectedBytes[i*4+1]<100 && rejectedBytes[i*4]<120),"Rejected regions render in red on the canvas");
            var rejectedEncoder=new PngBitmapEncoder();rejectedEncoder.Frames.Add(BitmapFrame.Create(rejectedBitmap));
            using(var rejectedFile=File.Create(Path.Combine(directory,"rejected-regions.png")))rejectedEncoder.Save(rejectedFile);
            var cleanupLog=AppLog.ReadAfter(0).Text;
            Check(cleanupLog.Contains("[Artifact cleanup] Before region outline: removed") && cleanupLog.Contains("Raw SAM masks retained."),"Session log proves pre-outline cleanup while documenting recoverability");
            Check(!layerList.Items.OfType<ListBoxItem>().Any(i=>i.Tag is CutLayer c && c.Status=="Artifact"),"Removed artifacts disappear from the layers panel");
            projectPath=Path.Combine(directory,"cleanup.cuttr");await SaveProject(false);await OpenPath(projectPath);
            Check(document!.ArtifactThreshold==1000000 && artifactThreshold.Text=="1000000","Portable projects retain cleanup settings");
            Check(document.SourceRegions.Any(r=>r.IsRejected),"Portable projects retain red rejection diagnostics");
            artifactThreshold.Text="0";await ProcessDocument();
            Check(document!.Outputs.Count>0 && document.Metrics!.Generated==0 && document.Metrics.CoverageVerified,"Disabling cleanup restores layers from saved masks without inference");
            SetMode("Source");
            document.Outputs.Clear();document.Results.Clear();document.OutputBuilds.Clear();
            document.HasProcessed=false;document.OutputStale=true;
            SetMode("Output");await WaitForPreview();
            Check(document.Outputs.Count>0 && document.Metrics!.Generated==0,"Entering Output creates its layer list automatically from existing source regions");
            isolate.IsChecked=true;UpdatePreview();FitSelection();
            Width=MinWidth;Height=MinHeight;await Dispatcher.Yield(DispatcherPriority.Render);UpdateLayout();
            var iconPosition=regionAcquisitionButton.TranslatePoint(new Point(),(UIElement)Content);
            Check(iconPosition.X>=0 && iconPosition.X+regionAcquisitionButton.ActualWidth<=((FrameworkElement)Content).ActualWidth,"Region settings icon fits the minimum window");
            var exportIconPosition=exportSettingsButton.TranslatePoint(new Point(),(UIElement)Content);
            Check(exportIconPosition.X>=0 && exportIconPosition.X+exportSettingsButton.ActualWidth<=((FrameworkElement)Content).ActualWidth,"Export settings icon fits the minimum window");
            regionAcquisitionPopup.IsOpen=true;await Dispatcher.Yield(DispatcherPriority.Render);((FrameworkElement)regionAcquisitionPopup.Child).UpdateLayout();
            foreach(var field in new FrameworkElement[]{maskOutline,maskFeather,maskOverride,outlinedPreview,artifactThreshold,minIslandAlpha,capHoles,regionOutline})
                Check(field.IsVisible && field.ActualHeight>=(field is CheckBox?16:25),"Region menu control is visible and usable: "+field.GetType().Name);
            var menuSurface=(FrameworkElement)regionAcquisitionPopup.Child;
            var menuBitmap=new RenderTargetBitmap((int)menuSurface.ActualWidth,(int)menuSurface.ActualHeight,96,96,PixelFormats.Pbgra32);menuBitmap.Render(menuSurface);
            var menuEncoder=new PngBitmapEncoder();menuEncoder.Frames.Add(BitmapFrame.Create(menuBitmap));
            using(var file=File.Create(Path.Combine(directory,"region-settings-menu.png")))menuEncoder.Save(file);
            regionAcquisitionPopup.IsOpen=false;
            exportSettingsPopup.IsOpen=true;await Dispatcher.Yield(DispatcherPriority.Render);((FrameworkElement)exportSettingsPopup.Child).UpdateLayout();
            Check(exportWithMask.IsVisible && maskRing.IsVisible && maskRing.ActualHeight>=25,"Export settings popup controls are visible and usable");
            exportSettingsPopup.IsOpen=false;
            var exportHelpIcons=Descendants(exportSettingsPopup.Child).OfType<TextBlock>().Where(item=>item.Text=="?" && item.Focusable).ToArray();
            Check(exportHelpIcons.Length==2,"Export settings expose two keyboard-focusable help icons");
            await CheckExportPopupEscape(exportWithMask,"Escape closes export settings from the mask checkbox and restores button focus");
            await CheckExportPopupEscape(maskRing,"Escape closes export settings from the ring field and restores button focus");
            await CheckExportPopupEscape(exportHelpIcons[0],"Escape closes export settings from the first help icon and restores button focus");
            await CheckExportPopupEscape(exportHelpIcons[1],"Escape closes export settings from the second help icon and restores button focus");
            var surface=(FrameworkElement)Content;
            var bitmap=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var file=File.Create(Path.Combine(directory,"toolbar.png")))encoder.Save(file);
            File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="passed",checks}));
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally {dirty=false;closingApproved=true;Close();}
    }
}
