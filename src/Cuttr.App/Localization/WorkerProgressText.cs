namespace Cuttr.App;

internal static class WorkerProgressText
{
    internal static string Translate(string message)
    {
        if(message=="Preparing project archive")return L.Get("AxFiAr");
        if(message=="Finalizing project archive")return L.Get("AxFiFn");
        if(message=="Reading project manifest")return L.Get("AxFiMf");
        if(message=="Restoring project assets")return L.Get("AxFiAs");
        if(message=="Reading PNG image")return L.Get("AxFiPn");
        if(message=="Preparing source pixels")return L.Get("AxFiPx");
        if(message.StartsWith("Tracing layer outline / ",StringComparison.Ordinal))return L.Format("AxFiTr",message["Tracing layer outline / ".Length..]);
        if(message.StartsWith("Rebuilding layer / ",StringComparison.Ordinal))return L.Format("AxFiLy",message["Rebuilding layer / ".Length..]);
        if(message == "Counting region work") return L.Get("RPrg04");
        if(message == "Region work planned") return L.Get("RPrg05");
        if(message == "Region work complete") return L.Get("RPrg06");
        if(message.StartsWith("Fitting source regions / ", StringComparison.Ordinal)) return L.Format("RPrg07", message[25..]);
        if(message.StartsWith("Fitting alpha boundary / ", StringComparison.Ordinal)) return L.Format("RPrg08", message[25..]);
        if(message.StartsWith("Finding mask / ", StringComparison.Ordinal)) return L.Format("RPrg09", message[15..]);
        if(message.StartsWith("Encoding source / ", StringComparison.Ordinal)) return L.Format("RPrg10", message[18..]);
        if(message == "Finishing output layers") return L.Get("ACut06");
        if(message.StartsWith("Finished output layer / ", StringComparison.Ordinal)) return L.Format("ACut07", message[24..]);
        if(message.StartsWith("Preparing output geometry / ", StringComparison.Ordinal)) return L.Format("ACut08", message[28..]);
        if(message == "Preparing output layers") return L.Get("ACut02");
        if(message.StartsWith("Preparing output / ", StringComparison.Ordinal)) return L.Format("ACut03", message[19..]);
        if(message.StartsWith("Finished output / ", StringComparison.Ordinal)) return L.Format("ACut04", message[18..]);
        if(message == "Reading Photoshop document") return L.Get("ALSLGO");
        if(message == "Compositing source document") return L.Get("CQ3eNc");
        if(message == "Compositing source layer visibility") return L.Get("EbhVkr");
        if(message == "Loading local SAM 3 on the GPU") return L.Get("B3DY6P");
        if(message.StartsWith("Loading local SAM 3 at ", StringComparison.Ordinal)) return L.Format("SResLd",message[23..]);
        if(message == "Output updated") return L.Get("CxQLVQ");
        if(message == "Saving project images") return L.Get("DFFMjT");
        if(message == "Verifying project images") return L.Get("DFe35Y");
        if(message == "Creating layered Photoshop document") return L.Get("AwdOef");
        if(message == "Writing Photoshop layers and composite") return L.Get("CaPIM1");
        if(message == "Verifying exported Photoshop document") return L.Get("AizTEy");
        if(message.StartsWith("Importing ", StringComparison.Ordinal)) return L.Format("CeP4EM", message[10..]);
        if(message.StartsWith("Separating parts / ", StringComparison.Ordinal)) return L.Format("CoYu7t", message[19..]);
        if(message.StartsWith("Rendering final cuts / ", StringComparison.Ordinal)) return L.Format("EGS9yZ", message[23..]);
        if(message.StartsWith("Building outlined parts / ", StringComparison.Ordinal)) return L.Format("BbZwQo", message[26..]);
        if(message.StartsWith("Exporting ", StringComparison.Ordinal)) return L.Format("Ac3rS2", message[10..]);
        if(message.StartsWith("Fitting part boundaries / ", StringComparison.Ordinal)) return L.Format("A3s503", message[26..]);
        return message;
    }
}
