using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Cuttr.App;

// A desktop session has one tabbed editor. External open requests enter the
// same serialized document-open path as File > Open and drag-and-drop.
internal sealed class EditorConnection : IDisposable
{
    private static readonly string Name=$"Cuttr.Documents.{Process.GetCurrentProcess().SessionId}";
    private readonly Mutex instance=new(false,@"Local\"+Name,out _);
    private readonly CancellationTokenSource stop=new();

    internal bool Claim()
    {
        try { return instance.WaitOne(0); }
        catch(AbandonedMutexException) { return true; }
    }

    internal static void Forward(string[] paths)
    {
        using var pipe=new NamedPipeClientStream(".",Name,PipeDirection.InOut,PipeOptions.CurrentUserOnly);
        pipe.Connect(15000);
        using var writer=new StreamWriter(pipe,new UTF8Encoding(false),leaveOpen:true){AutoFlush=true};
        using var reader=new StreamReader(pipe);
        writer.WriteLine(JsonSerializer.Serialize(paths));
        if(!int.TryParse(reader.ReadLine(),out _))throw new IOException("The editor could not accept the open request.");
    }

    internal async Task Listen(EditorWindow shell)
    {
        var token=stop.Token;
        while(!token.IsCancellationRequested)
        {
            try
            {
                using var pipe=new NamedPipeServerStream(Name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var reader=new StreamReader(pipe,leaveOpen:true);
                using var writer=new StreamWriter(pipe,new UTF8Encoding(false),leaveOpen:true){AutoFlush=true};
                var line=await reader.ReadLineAsync(timeout.Token);
                var paths=JsonSerializer.Deserialize<string[]>(line ?? "") ?? [];
                if(paths.Any(p=>!Path.IsPathFullyQualified(p) || !File.Exists(p) ||
                    Path.GetExtension(p).ToLowerInvariant() is not (".cuttr" or ".psd" or ".psb" or ".png")))
                {
                    await writer.WriteLineAsync("Invalid document path");
                    continue;
                }
                // Acknowledge queueing immediately. Loading is verified separately
                // by project_open_receipt once the worker has restored the document.
                await writer.WriteLineAsync(Environment.ProcessId.ToString());
                _=shell.Dispatcher.BeginInvoke(new Action(async ()=>
                {
                    if(shell.WindowState==System.Windows.WindowState.Minimized)shell.WindowState=System.Windows.WindowState.Normal;
                    shell.Activate();
                    await shell.OpenFiles(paths);
                }));
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested) { return; }
            catch(Exception e) when(e is IOException or JsonException or OperationCanceledException or ArgumentException)
            { AppLog.Write("Editor",e.Message); }
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
        instance.Dispose();
    }
}
