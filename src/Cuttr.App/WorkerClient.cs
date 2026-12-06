using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Cuttr.App;

public sealed class WorkerClient(string? sharedDirectory=null) : IDisposable
{
    private Process? process;
    private readonly SemaphoreSlim gate = new(1);
    private readonly object stdinLock = new();
    private readonly StringBuilder errors = new();
    public string DirectoryPath { get; } = sharedDirectory ?? Path.Combine(
        App.IsTestRun ? App.Artifacts : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cuttr"),
        "sessions", Guid.NewGuid().ToString("N"));
    public event Action<string, int, int, int?, int?, RegionWorkProgress?>? Progress;
    public event Action<FitFrame>? FitFrame;
    public string Asset(string relative)
    {
        var path = Path.GetFullPath(Path.Combine(DirectoryPath, relative));
        if (!path.StartsWith(DirectoryPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(L.Get("A9SeBG"));
        return path;
    }
    private void Start()
    {
        if (process is { HasExited: false }) return;
        process?.Dispose();
        process = null;
        var python = Path.Combine(App.Root, ".venv", "Scripts", "python.exe");
        if (!File.Exists(python)) throw new FileNotFoundException(L.Get("CUVddU"));
        Directory.CreateDirectory(DirectoryPath);
        var info = new ProcessStartInfo(python) { WorkingDirectory = App.Root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false) };
        info.ArgumentList.Add("-u");
        info.ArgumentList.Add(Path.Combine(App.Root, "backend", "worker.py"));
        info.ArgumentList.Add(DirectoryPath);
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        process = Process.Start(info) ?? throw new InvalidOperationException(L.Get("By0v3J"));
        AppLog.Write("Worker",$"Started PID {process.Id}; session: {DirectoryPath}");
        lock (errors) errors.Clear();
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) { AppLog.Write("Worker stderr",e.Data); lock (errors) { errors.AppendLine(e.Data); if (errors.Length > 12000) errors.Remove(0, errors.Length - 12000); } } };
        process.BeginErrorReadLine();
    }
    internal static void CleanupInterruptedOutput(string op,string? output,string requestId)
    {
        if(op is not ("save" or "export" or "export_outlined") || string.IsNullOrWhiteSpace(output) ||
            !Guid.TryParseExact(requestId,"N",out _))return;
        try
        {
            var destination=Path.GetFullPath(output);
            var temporary=destination+"."+requestId+".tmp";
            if(File.Exists(temporary))File.Delete(temporary);
        }
        catch(ArgumentException) { }
        catch(NotSupportedException) { }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
    }
    public async Task<T> Send<T>(string op, Document? document = null, string? path = null, CancellationToken token = default, object? options = null, bool reportProgress = true,
        Func<JsonElement,Task>? fillerFrame=null)
    {
        await gate.WaitAsync(token);
        var requestWatch=Stopwatch.StartNew();
        var id = Guid.NewGuid().ToString("N");
        bool cancellationRegistered=false;
        try
        {
            // Callers pass an isolated calculation request or hold the editor
            // blocked for save/import/preview. Serialize that stable input away
            // from the dispatcher, along with process startup.
            var encoded = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested(); Start();
                using var timing = UiPerformance.Measure("worker request encode");
                var tempToken=op is "save" or "export" or "export_outlined"?id:null;
                return Json.Encode(new { id, op, document, path, options, tempToken, documentResultFile = typeof(T) == typeof(Document) });
            },token).ConfigureAwait(false);
            var running = process!;
            bool cooperative=op=="reconstruction_preview";
            using var cancellation = token.Register(() => { try { if (!running.HasExited)
                {
                    if(cooperative){lock(stdinLock){running.StandardInput.WriteLine(Json.Encode(new{id,op="cancel_preview",options=new{requestId=id}}));running.StandardInput.Flush();}}
                    else running.Kill(true);
                } } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
            cancellationRegistered=true;
            AppLog.Write("Request",$"{op} [{id}] path={path ?? "-"}; layers={document?.Layers.Count ?? 0}; source regions={document?.SourceRegions.Count ?? 0}; outputs={document?.Outputs.Count ?? 0}");
            if(document!=null && op is "process" or "create_regions" or "create_editable_regions" or "fit_regions" or "refit_regions")
            {
                AppLog.Write("Region fitting",$"enabled={document.CollapseSharedSpaces}; iterations={document.CollapseIterations}; snap={document.CollapseSnapDistance}px; movement={document.CollapseMaxMovement}px; follow alpha={document.CollapseFollowAlpha}; cached Bezier baselines={document.SourceRegions.Count(r=>r.UncollapsedContours.Count>0)}");
                AppLog.Write("Settings",$"threshold={document.Threshold}; SAM resolution={document.SamResolution}; split islands={document.SplitIslands}; cap holes={document.CapHoles}; artifacts={document.ArtifactThreshold}; island alpha={document.MinIslandAlpha}%; outline={document.MaskOutline}; feather={document.MaskFeather}; export mask={document.ExportWithMask}; mask ring={document.MaskRing}; region outline={Preferences.Current.RegionOutline}");
                foreach(var layer in document.Layers.Where(l=>l.Cut && l.HasPixels))
                    AppLog.Write("Source",$"{layer.Name} [{layer.Id}]: {layer.Width}x{layer.Height} at ({layer.Left},{layer.Top}); fingerprint={layer.Fingerprint}");
            }
            await WriteLineAsync(running, encoded);
            while (true)
            {
                string? line = await running.StandardOutput.ReadLineAsync(cooperative?CancellationToken.None:token);
                if (line == null) { token.ThrowIfCancellationRequested(); lock (errors) throw new IOException(L.Concat(L.Get("B0LtwK"),errors.ToString())); }
                JsonDocument parsed;
                // Region manifests can be several MB. Do not parse/decode them
                // on the dispatcher that initiated this request.
                try { parsed=await Task.Run(()=>JsonDocument.Parse(line),cooperative?CancellationToken.None:token).ConfigureAwait(false); }
                catch(JsonException) { AppLog.Write("Worker stdout",line);continue; }
                using var json = parsed;
                var root = json.RootElement;
                if(root.ValueKind!=JsonValueKind.Object || !root.TryGetProperty("id",out var responseId) || responseId.ValueKind!=JsonValueKind.String)
                { AppLog.Write("Worker stdout",line);continue; }
                if (responseId.GetString() != id) { AppLog.Write("Worker",$"Ignored response for another request: {responseId}");continue; }
                var kind = root.GetProperty("event").GetString();
                // Region-work steps flood the log; the UI progress bar still receives them below.
                if(kind=="progress" && !root.TryGetProperty("regionWork",out _))AppLog.Write("Progress",$"{op} [{id}]: {root.GetProperty("message").GetString()} ({root.GetProperty("current")}/{root.GetProperty("total")})");
                if (kind == "progress")
                {
                    if(reportProgress)Progress?.Invoke(WorkerProgressText.Translate(root.GetProperty("message").GetString()!),
                        root.GetProperty("current").GetInt32(), root.GetProperty("total").GetInt32(),
                        root.TryGetProperty("completedLayers",out var completedLayers)?completedLayers.GetInt32():null,
                        root.TryGetProperty("totalLayers",out var totalLayers)?totalLayers.GetInt32():null,
                        root.TryGetProperty("regionWork",out var regionWork)?Json.Decode<RegionWorkProgress>(regionWork.GetRawText()):null);
                }
                else if(kind=="fillerFrame")
                {
                    if(!token.IsCancellationRequested && fillerFrame!=null)await fillerFrame(root).ConfigureAwait(false);
                }
                else if (kind == "fitFrame")
                {
                    var frame=Json.Decode<FitFrame>(root.GetRawText());
                    FitFrame?.Invoke(frame);
                }
                else if (kind == "fitControl") { }
                else if (kind is "result" or "error" && token.IsCancellationRequested)throw new OperationCanceledException(token);
                else if (kind == "error") throw new InvalidOperationException(root.GetProperty("message").GetString());
                else if (kind == "result")
                {
                    T result;
                    if (root.TryGetProperty("documentResultFile", out var manifest) && manifest.GetBoolean())
                    {
                        var resultPath = Asset($"document-result-{id}.json");
                        try
                        {
                            using var stream = File.OpenRead(resultPath);
                            result = await JsonSerializer.DeserializeAsync<T>(stream, Json.Options, token).ConfigureAwait(false)
                                ?? throw new InvalidDataException(L.Get("B1Xfkt"));
                        }
                        finally { File.Delete(resultPath); }
                    }
                    else result = Json.Decode<T>(root.GetProperty("data").GetRawText());
                    if(op=="process" && result is Document completed && completed.Metrics is {} cleanup)
                    {
                        AppLog.Write("Artifact cleanup",$"Before region outline: removed {cleanup.PreOutlineArtifactIslands} clumps / {cleanup.PreOutlineArtifactPixels} selection pixels; after ownership: removed {cleanup.ArtifactLayers} output layers / {cleanup.ArtifactPixels} source pixels. Raw SAM masks retained.");
                        AppLog.Write("Artifact cleanup",$"Excluded {cleanup.RejectedPixels} source pixels in total; rejected areas are marked red in the source region view.");
                        if(cleanup.ParentChildCollapses>0)
                            AppLog.Write("Selection collapse",$"Combined {cleanup.ParentChildCollapses} near-identical anatomical parent/child detections and reassigned {cleanup.ParentChildReassignedPixels} residual pixels to the more specific cuts.");
                    }
                    AppLog.Write("Worker",$"Completed {op} [{id}] in {requestWatch.Elapsed.TotalSeconds:F2}s; response chars={line.Length}");
                    return result;
                }
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            AppLog.Write("Worker",$"Cancelled {op} [{id}] after {requestWatch.Elapsed.TotalSeconds:F2}s");
            // Wait for the killed worker before another request can reuse it.
            if (cancellationRegistered && op!="reconstruction_preview" && process is { } stopped)
            {
                try { await stopped.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (TimeoutException) { }
            }
            CleanupInterruptedOutput(op,path,id);
            throw new OperationCanceledException(token);
        }
        catch(Exception error)
        {
            CleanupInterruptedOutput(op,path,id);
            AppLog.Write("Worker error",$"{op} [{id}] after {requestWatch.Elapsed.TotalSeconds:F2}s\n{error}");
            throw;
        }
        finally { gate.Release(); }
    }
    private async Task WriteLineAsync(Process running, string encoded)
    {
        lock (stdinLock)
        {
            running.StandardInput.WriteLine(encoded);
            running.StandardInput.Flush();
        }
        await Task.CompletedTask;
    }
    public void SendFitControl(string sessionId, string command)
    {
        if (process is not { HasExited: false } running) return;
        var id = Guid.NewGuid().ToString("N");
        var encoded = Json.Encode(new { id, op = "fit_control", options = new { sessionId, command } });
        lock (stdinLock)
        {
            running.StandardInput.WriteLine(encoded);
            running.StandardInput.Flush();
        }
    }
    public void Dispose()
    {
        AppLog.Write("Worker",$"Closing session: {DirectoryPath}");
        try { if (process is { HasExited: false }) { process.Kill(true); process.WaitForExit(2000); } } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
        process?.Dispose();
        // Only this instance's generated session directory is removed. Saved
        // .cuttr archives already contain their source images and active cuts.
        try { if (sharedDirectory==null && Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
