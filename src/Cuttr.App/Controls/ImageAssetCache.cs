using System.IO;
using System.Windows.Media.Imaging;

namespace Cuttr.App.Controls;

// Session assets are immutable files; decode size is part of their display identity.
// Active scenes own their bitmaps independently of this bounded reuse cache.
internal static class ImageAssetCache
{
    private sealed class Entry(Task<BitmapImage> value)
    {
        internal readonly Task<BitmapImage> Value = value;
        internal long Bytes, Used = Environment.TickCount64;
    }
    private static readonly object gate = new();
    private static readonly Dictionary<(string Path, int Width), Entry> entries = [];
    private static readonly SemaphoreSlim decoders = new(2);
    internal const long BudgetBytes = 384L * 1024 * 1024;
    private static long bytes;
    internal static long CachedBytes { get { lock (gate) return bytes; } }

    internal static Task<BitmapImage> GetAsync(string path, int width = 0)
    {
        var key = (Path.GetFullPath(path), width);
        lock (gate)
        {
            if (entries.TryGetValue(key, out var entry))
            { entry.Used = Environment.TickCount64; UiPerformance.Record("image cache hit", 0); return entry.Value; }
            UiPerformance.Record("image cache miss", 0);
            var completion = new TaskCompletionSource<BitmapImage>(TaskCreationOptions.RunContinuationsAsynchronously);
            entry = new(completion.Task); entries[key] = entry;
            _ = DecodeAsync(key, entry, completion);
            return completion.Task;
        }
    }

    private static async Task DecodeAsync((string Path, int Width) key, Entry entry, TaskCompletionSource<BitmapImage> completion)
    {
        try
        {
            await decoders.WaitAsync().ConfigureAwait(false);
            BitmapImage bitmap;
            try { bitmap = await Task.Run(() => ImageCanvas.LoadBitmap(key.Path, key.Width)).ConfigureAwait(false); }
            finally { decoders.Release(); }
            lock (gate)
            {
                entry.Bytes = (long)bitmap.PixelWidth * bitmap.PixelHeight * 4;
                bytes += entry.Bytes;
                foreach (var victim in entries.Where(p => p.Value.Bytes > 0).OrderBy(p => p.Value.Used).ToArray())
                {
                    if (bytes <= BudgetBytes) break;
                    entries.Remove(victim.Key); bytes -= victim.Value.Bytes;
                }
            }
            completion.TrySetResult(bitmap);
        }
        catch (Exception error)
        {
            lock (gate) { if (entries.GetValueOrDefault(key) == entry) entries.Remove(key); }
            completion.TrySetException(error);
        }
    }
}
