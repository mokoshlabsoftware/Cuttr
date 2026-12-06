using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;

namespace Cuttr.App;

// Opt-in counters: no logging, timers or allocation on the normal render path.
internal static class UiPerformance
{
    internal static bool Enabled = Environment.GetEnvironmentVariable("CUTTR_UI_PROFILE") == "1";
    private static readonly ConcurrentDictionary<string, ConcurrentQueue<double>> samples = new();
    internal static IDisposable? Measure(string name) => Enabled ? new Measurement(name) : null;
    internal static void Record(string name, double milliseconds)
    {
        if (!Enabled) return;
        var queue = samples.GetOrAdd(name, _ => new());
        queue.Enqueue(milliseconds);
        while (queue.Count > 4096) queue.TryDequeue(out _);
    }
    internal static void Reset() => samples.Clear();
    internal static int Count(string name) => samples.TryGetValue(name, out var values) ? values.Count : 0;
    internal static object Summary() => samples.OrderBy(p => p.Key).ToDictionary(p => p.Key, p =>
    {
        var values = p.Value.Order().ToArray();
        return new { count = values.Length, totalMs = values.Sum(), p50Ms = values[values.Length / 2],
            p95Ms = values[Math.Min(values.Length - 1, (int)(values.Length * .95))], maxMs = values[^1] };
    });
    internal static void ExportSession()
    {
        if (!Enabled || App.IsTestRun) return;
        try
        {
            var directory=Path.Combine(App.Artifacts, "ui-performance");Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory,$"session-{Environment.ProcessId}.json"),Json.Encode(new
            { timings=Summary(),workingSet=Environment.WorkingSet,totalAllocatedBytes=GC.GetTotalAllocatedBytes() }));
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        { AppLog.Write("UI profile",error.Message); }
    }
    private sealed class Measurement(string name) : IDisposable
    {
        private readonly long started = Stopwatch.GetTimestamp();
        public void Dispose() => Record(name, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }
}
