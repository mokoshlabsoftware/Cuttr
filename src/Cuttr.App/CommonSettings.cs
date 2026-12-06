using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cuttr.App;

internal sealed record CommonSettings
{
    [JsonRequired] public int Version { get; init; } = 1;
    [JsonRequired] public double OutlineExpansionPx { get; set; } = 3.5;
    [JsonRequired] public int AlphaMagnetPx { get; set; } = 15;
    [JsonRequired] public int JointBlurPx { get; set; } = 10;
    [JsonRequired] public int JointScalePercent { get; set; } = 90;
    [JsonRequired] public int SamplingRadius { get; set; } = 21;
    [JsonRequired] public int DonorInset { get; set; } = 9;
    [JsonRequired] public int DistanceBlur { get; set; } = 20;
    [JsonRequired] public int CrossBlur { get; set; }
    [JsonRequired] public bool SampleInterior { get; set; }

    internal FillerSettings FillDefaults => new() { SampleAllSides=true,SampleInterior=SampleInterior, SamplingRadius=SamplingRadius,
        DonorInset=DonorInset, DistanceBlur=DistanceBlur, CrossBlur=CrossBlur };

    internal sealed record Field(string Label, int Min, int Max, Func<CommonSettings,double> Get, Action<CommonSettings,double> Set);
    internal static readonly Field[] Fields = [
        new("CmOutl",0,64,s=>s.OutlineExpansionPx,(s,v)=>s.OutlineExpansionPx=v),
        new("CmMagn",0,64,s=>s.AlphaMagnetPx,(s,v)=>s.AlphaMagnetPx=(int)v),
        new("CmBlur",0,128,s=>s.JointBlurPx,(s,v)=>s.JointBlurPx=(int)v),
        new("CmScal",1,100,s=>s.JointScalePercent,(s,v)=>s.JointScalePercent=(int)v),
        new("CmSamp",1,128,s=>s.SamplingRadius,(s,v)=>s.SamplingRadius=(int)v),
        new("CmCler",0,64,s=>s.DonorInset,(s,v)=>s.DonorInset=(int)v),
        new("CmDist",0,300,s=>s.DistanceBlur,(s,v)=>s.DistanceBlur=(int)v),
        new("CmCros",0,128,s=>s.CrossBlur,(s,v)=>s.CrossBlur=(int)v)
    ];

    private static readonly JsonSerializerOptions Format = new() { PropertyNamingPolicy=JsonNamingPolicy.CamelCase, WriteIndented=true };
    private static string SessionPath => Path.Combine(Path.GetDirectoryName(Preferences.SettingsPath)!, "common-settings.json");
    internal static CommonSettings Current { get; private set; } = new();
    internal static string? LoadError { get; private set; }

    internal static CommonSettings Read(string path)
    {
        var value=JsonSerializer.Deserialize<CommonSettings>(File.ReadAllText(path),Format);
        if(value==null || value.Version!=1 || Fields.Any(f=>f.Get(value)<f.Min || f.Get(value)>f.Max))
            throw new InvalidDataException(L.Get("CmBadJ"));
        return value;
    }

    internal static void Load()
    {
        if(App.IsTestRun || !File.Exists(SessionPath))return;
        try { Current=Read(SessionPath); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { LoadError=ex.Message; App.LogException(ex,"Reading common settings"); }
    }

    internal void Write(string path) => Preferences.WriteAtomic(path,JsonSerializer.Serialize(this,Format));
    internal void Apply()
    {
        if(!App.IsTestRun)Write(SessionPath);
        Current=this with {};
        LoadError=null;
    }
}
