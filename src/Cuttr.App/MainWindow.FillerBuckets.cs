using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Cuttr.App;

public partial class MainWindow
{
    private SourceLayer? FillerTarget(SourceLayer owner) => owner.FillerOutline!=null ? owner :
        document?.Layers.FirstOrDefault(l=>l.FillerOutline!=null && LayerIsVisible(l) &&
            (l.FillOccluderId==owner.Id || l.MergeInputs?.ContainsKey(owner.Id)==true));

    private sealed class FillerFrames(MainWindow window,SourceLayer owner,Point? point,Func<bool> current) : IDisposable
    {
        private WriteableBitmap? bitmap;
        public bool Shown=>bitmap!=null;
        public object Options => new{owner=owner.Id,focus=point is {} p?new[]{p.X,p.Y}:null};
        public void Clear()=>window.imageCanvas.ClearDraft(bitmap);
        public void Dispose()=>Clear();
        public async Task Receive(JsonElement packet)
        {
            if(packet.TryGetProperty("base",out var data))
            {
                using var input=new MemoryStream(data.GetBytesFromBase64());
                var decoded=BitmapFrame.Create(input,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
                var frame=new FormatConvertedBitmap(decoded,PixelFormats.Bgra32,null,0);frame.Freeze();
                var bounds=new Rect(packet.GetProperty("left").GetInt32(),packet.GetProperty("top").GetInt32(),
                    frame.PixelWidth,frame.PixelHeight);
                await window.Dispatcher.InvokeAsync(()=>{
                    if(!current() || window.beforeEffects || window.mode!="Source")return;
                    bitmap=new WriteableBitmap(frame);
                    window.imageCanvas.SetDraftPixels(owner.Id,bitmap,bounds);
                });
            }
            else
            {
                var tiles=packet.GetProperty("tiles").EnumerateArray().Select(t=>
                    (Rect:new Int32Rect(t.GetProperty("x").GetInt32(),t.GetProperty("y").GetInt32(),
                        t.GetProperty("w").GetInt32(),t.GetProperty("h").GetInt32()),Pixels:t.GetProperty("pixels").GetBytesFromBase64())).ToArray();
                await window.Dispatcher.InvokeAsync(()=>{
                    if(!current() || bitmap==null)return;
                    foreach(var t in tiles)bitmap.WritePixels(t.Rect,t.Pixels,t.Rect.Width*4,0);
                });
            }
        }
    }
}
