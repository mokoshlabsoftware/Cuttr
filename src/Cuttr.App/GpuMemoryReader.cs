using System.Diagnostics;
using System.Globalization;
using System.IO;
using Microsoft.VisualBasic.FileIO;

namespace Cuttr.App;

internal sealed record GpuMemoryReading(int Index,string Name,double FreeMiB,double TotalMiB)
{
    internal bool Low => FreeMiB<1024 || FreeMiB/TotalMiB<.1;
}

internal static class GpuMemoryReader
{
    // This query must never join WorkerClient's request queue or initialize CUDA.
    // Process startup, driver queries and parsing all run off the dispatcher.
    internal static Task<IReadOnlyList<GpuMemoryReading>> ReadAsync(CancellationToken token)=>Task.Run(async ()=>
    {
        token.ThrowIfCancellationRequested();
        var executable=new[]{Path.Combine(Environment.SystemDirectory,"nvidia-smi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"NVIDIA Corporation","NVSMI","nvidia-smi.exe")}
            .FirstOrDefault(File.Exists)??"nvidia-smi.exe";
        var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        info.ArgumentList.Add("--query-gpu=index,name,memory.free,memory.total");
        info.ArgumentList.Add("--format=csv,noheader,nounits");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(3));
        using var process=Process.Start(info)??throw new IOException("GPU memory query could not start.");
        try
        {
            var output=process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors=process.StandardError.ReadToEndAsync(timeout.Token);
            await Task.WhenAll(output,errors,process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            if(process.ExitCode!=0)throw new IOException("GPU memory query failed: "+(await errors).Trim());
            return Parse(await output);
        }
        finally
        {
            // A hung driver query cannot accumulate processes at each timer tick.
            try{if(!process.HasExited)process.Kill();}
            catch(InvalidOperationException){}
            catch(System.ComponentModel.Win32Exception){}
        }
    },token);

    internal static IReadOnlyList<GpuMemoryReading> Parse(string csv)
    {
        using var reader=new TextFieldParser(new StringReader(csv)){HasFieldsEnclosedInQuotes=true,TrimWhiteSpace=true};
        reader.SetDelimiters(",");
        var readings=new List<GpuMemoryReading>();
        while(!reader.EndOfData)
        {
            var fields=reader.ReadFields();
            if(fields is not {Length:4} || !int.TryParse(fields[0],NumberStyles.None,CultureInfo.InvariantCulture,out var index) || index<0 ||
                !double.TryParse(fields[2],NumberStyles.Float,CultureInfo.InvariantCulture,out var free) ||
                !double.TryParse(fields[3],NumberStyles.Float,CultureInfo.InvariantCulture,out var total) ||
                !double.IsFinite(free) || !double.IsFinite(total) || free<0 || total<=0 || free>total)continue;
            readings.Add(new(index,fields[1],free,total));
        }
        return readings.OrderBy(r=>r.Index).ToArray();
    }
}
