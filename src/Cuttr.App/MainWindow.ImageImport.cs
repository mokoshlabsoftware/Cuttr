using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Cuttr.App;

public partial class MainWindow
{
    private static bool IsPng(string path) => Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase);

    private async Task ChooseSourceReplacement(SourceLayer source)
    {
        if(busy || document?.Layers.Contains(source)!=true)return;
        var picker=new OpenFileDialog{Title=L.Get("SrcRld"),Filter=L.Get("SrcPng")};
        if(projectPath!=null)picker.InitialDirectory=Path.GetDirectoryName(projectPath);
        if(picker.ShowDialog(Shell)==true)await ReloadSource(source,picker.FileName);
    }

    private Task ReloadSource(SourceLayer source,string path)=>RunBusy(L.Get("SrcRld"),async token=>{
        int width,height;
        using(var stream=File.OpenRead(path))
        {
            var frame=BitmapFrame.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
            width=frame.PixelWidth;height=frame.PixelHeight;
        }
        bool resize=width!=source.Width || height!=source.Height;
        if(resize && MessageBox.Show(Shell,L.Format("SrcFit",width,height,source.Width,source.Height),L.Get("SrcRld"),
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
            throw new OperationCanceledException();
        var updated=await worker.Send<Document>("reload_source",document,path:path,token:token,
            options:new{layerId=source.Id,resize});
        token.ThrowIfCancellationRequested();
        document=updated;
        SelectLayerRow(updated.Layers.Single(l=>l.Id==source.Id));
        graph.Bind(updated);MarkEdited(false);SetMode("Source");
        L.Set(status,"Text",L.Format("SrcDid",source.Name));
    },filePath:path);

    private void PreviewImageFileDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths || !IsPng(paths[0])) return;
        e.Effects = busy ? DragDropEffects.None : e.AllowedEffects & DragDropEffects.Copy;
        e.Handled = true;
    }

    private async void HandleFileDrop(object sender, DragEventArgs e)
    {
        if (busy || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return;
        e.Handled = true;
        await Shell.OpenFiles(paths);
    }

    private Task PasteImage(IDataObject? data = null) => OutputWorkspace ? Task.CompletedTask : RunBusy(L.Get("ImgImp"), async token =>
    {
        data ??= Clipboard.GetDataObject();
        object? png = data?.GetData("PNG", false) ?? data?.GetData("image/png", false);
        using var encoded = png switch
        {
            Stream stream => stream,
            byte[] bytes => new MemoryStream(bytes, writable: false),
            _ => null
        };
        var bitmap = encoded == null ? data?.GetData(DataFormats.Bitmap) as BitmapSource : null;
        if (encoded == null && bitmap == null)
        {
            L.Set(status, "Text", L.Get("PstNoI"));
            return;
        }

        bitmap?.Freeze();
        Directory.CreateDirectory(worker.DirectoryPath);
        var path = Path.Combine(worker.DirectoryPath, Guid.NewGuid().ToString("N") + ".png");
        try
        {
            await Task.Run(async () =>
            {
                using var file = File.Create(path);
                if (encoded != null)
                {
                    if (encoded.CanSeek) encoded.Position = 0;
                    await encoded.CopyToAsync(file, token);
                }
                else
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap!));
                    encoder.Save(file);
                }
            }, token);
            await ImportImage(path, L.Get("PstNam"), token);
        }
        finally
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    });

    private async Task ImportImage(string path, string name, CancellationToken token)
    {
        var layer = await worker.Send<SourceLayer>("import_image", path: path, token: token, options: new { name });
        token.ThrowIfCancellationRequested();
        if(fileProgress.IsVisible)
        {
            fileProgress.FinishStage(L.Get("AxFiV0"));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        }

        bool newProject = document == null;
        document ??= new Document
        {
            Name = name, SourceName = name, Width = layer.Width, Height = layer.Height, LayerWorkspace = true,
            MaskOutline = 2, MaskFeather = 1
        };
        layer.Left = Math.Max(0, (document.Width - layer.Width) / 2);
        layer.Top = Math.Max(0, (document.Height - layer.Height) / 2);
        layer.Y += 170 * document.Layers.Count;
        var originals = document.LayerFolders.FirstOrDefault(f=>f.IsInitialImages);
        if (originals == null)
        {
            originals = new LayerFolder { Name = "Initial images", IsInitialImages = true };
            document.LayerFolders.Insert(0, originals);
        }
        layer.IsInitialImage = true;
        layer.FolderId = originals.Id;
        document.Layers.Add(layer);
        SelectLayerRow(layer);
        showMask = false;
        if (newProject)
        {
            regionPoints.IsChecked = true;
            graph.Bind(document);
            imageCanvas.RequestFit();
        }
        else graph.Rebuild();

        if (!layer.Name.Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)) filter.Clear();
        SetMode("Source");
        MarkEdited(false);
        if (cachedLayerRows.TryGetValue(layer, out var item)) layerList.ScrollIntoView(item.Row);
        L.Set(status, "Text", L.Format("ImgAdd", layer.Name));
    }
}
