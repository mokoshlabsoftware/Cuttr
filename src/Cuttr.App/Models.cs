using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cuttr.App;

public sealed class Document
{
    public int Version { get; set; } = 1;
    public bool LayerWorkspace { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public List<RecipeStep>? RecipeSteps { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? StackOrder { get; set; }
    public string Name { get; set; } = "Untitled";
    public string SourceName { get; set; } = "";
    public string? SourcePsd { get; set; }
    public string? SourcePreview { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public List<SourceLayer> Layers { get; set; } = [];
    public List<BezierRegion> SourceRegions { get; set; } = [];
    public List<BezierRegion> PartRegions { get; set; } = [];
    public double CurveTolerance { get; set; } = 1;
    public int CurveMaxSpan { get; set; } = 64;
    public List<PromptList> PromptLists { get; set; } = [];
    public List<Connection> Connections { get; set; } = [];
    public List<CutLayer> Outputs { get; set; } = [];
    public List<CutLayer> Results { get; set; } = [];
    public List<LayerFolder> LayerFolders { get; set; } = [];
    public bool OutputStale { get; set; }
    public bool HasProcessed { get; set; }
    public double Threshold { get; set; } = .25;
    public int SamResolution { get; set; } = 1008;
    public bool SplitIslands { get; set; } = true;
    public bool CapHoles { get; set; }
    public bool CollapseSharedSpaces { get; set; }
    public int CollapseIterations { get; set; } = 20;
    public double CollapseSnapDistance { get; set; } = 1;
    public double CollapseMaxMovement { get; set; } = 8;
    public bool CollapseFollowAlpha { get; set; } = true;
    public int LiveFitVersion { get; set; } = 4;
    public double LiveFitSpeed { get; set; } = 1;
    public double LiveFitJoinDistance { get; set; } = 2;
    public double LiveFitSmoothness { get; set; } = .5;
    public double LiveFitRuntimeLimit { get; set; } = 8;
    public bool LiveFitAttractAlpha { get; set; } = true;
    public double LiveFitMaxDisplacement { get; set; }
    public int ArtifactThreshold { get; set; } = 100;
    public double MinIslandAlpha { get; set; } = 4;
    public double MaskOutline { get; set; }
    public double MaskFeather { get; set; }
    public bool ExportWithMask { get; set; } = true;
    public int MaskRing { get; set; } = 100;
    public List<MaskAdjustment> MaskAdjustments { get; set; } = [];
    public string Mode { get; set; } = "Source";
    public double GraphZoom { get; set; } = 1;
    public double GraphX { get; set; }
    public double GraphY { get; set; }
    public Metrics? Metrics { get; set; }
    public Dictionary<string,OutputBuild> OutputBuilds { get; set; } = [];
}
public sealed class OutputBuild
{
    public string Hash { get; set; } = "";
    public Metrics Metrics { get; set; } = new();
}
public sealed class MaskAdjustment
{
    public string? CutId { get; set; }
    public string LayerId { get; set; } = "";
    public string Prompt { get; set; } = "";
    public double MaskOutline { get; set; }
    public double MaskFeather { get; set; }
}
public sealed class Metrics
{
    public int RebuiltLayers { get; set; }
    public int ReusedLayers { get; set; }
    public int ArtifactLayers { get; set; }
    public long ArtifactPixels { get; set; }
    public long RejectedPixels { get; set; }
    public int PreOutlineArtifactIslands { get; set; }
    public long PreOutlineArtifactPixels { get; set; }
    public int ParentChildCollapses { get; set; }
    public long ParentChildReassignedPixels { get; set; }
    public bool CoverageVerified { get; set; }
    public long SourcePixels { get; set; }
    public long AssignedPixels { get; set; }
    public long UnlabeledPixels { get; set; }
    public int Generated { get; set; }
    public int Reused { get; set; }
    public int Requested { get; set; }
    public int Masks { get; set; }
    public int Shared { get; set; }
    public long RemovedPixels { get; set; }
    public double PeakReservedMiB { get; set; }
}
public sealed record PaintBox(int X, int Y, int Width, int Height);

public sealed class SourceLayer
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,AnchorCommonArea>? CommonAreas { get; set; }
    public Dictionary<string,double>? CommonEdgeWidths { get; set; }
    public LayerBacking? Paint { get; set; }
    public PaintBox? PaintSelection { get; set; }
    public bool IsInitialImage { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsLatent { get; set; }
    public List<LayerEffect> Effects { get; set; } = [];
    public string? EffectSourceImage { get; set; }
    public string? BaseArtOriginal { get; set; }
    public List<ReconstructionAttachment> Reconstructions { get; set; } = [];
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "pixel";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsImportedImage { get; set; }
    public string Image { get; set; } = "";
    public string Thumbnail { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public BezierRegion? LayerOutline { get; set; }
    public BezierRegion? FillerOutline { get; set; }
    public FillerSettings? FillerSettings { get; set; }
    public LayerBacking? Backing { get; set; }
    public LayerBacking? VectorSource { get; set; }
    public string? VectorParentId { get; set; }
    public string? EyeSourceId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HairMotion { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? HairStrandState { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReconstructionSource? ReconstructionSource { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,JsonElement>? MergeInputs { get; set; }
    public string? FillOccluderId { get; set; }
    public CastShadowSettings? CastShadow { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FillerIsSilhouette { get; set; }
    public bool FillShapeFromCut { get; set; }
    public List<VectorClip> VectorClips { get; set; } = [];
    public BezierRegion? VectorOwnership { get; set; }
    // Immutable pixel walks used by the worker to refit a divided outline.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? DivideTrace { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ContactSeamsMigrated { get; set; }
    public int CurveSensitivity { get; set; } = 50;
    public BezierRegion? VectorOwnershipReference { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public BezierRegion? VectorExclusion { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public BezierRegion? BrowCutout { get; set; }
    public string? ParentId { get; set; }
    public string? FolderId { get; set; }
    public bool OutputVisible { get; set; } = true;
    public bool ShowRegions { get; set; } = true;
    public bool ShowPoints { get; set; } = true;
    public bool ShowAlphaCutout { get; set; } = true;
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Visible { get; set; } = true;
    public bool Cut { get; set; }
    public bool HasPixels { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
}
public sealed class FillerSettings
{
    public bool SampleAllSides { get; set; }
    public bool SampleInterior { get; set; }
    public int SamplingRadius { get; set; } = 21;
    public int DistanceBlur { get; set; } = 20;
    public int CrossBlur { get; set; }
    public int DonorInset { get; set; } = 9;
}
public sealed record ReconstructionSource(string LayerId, string AttachmentId, string EffectId, bool UseEffectMask);

public sealed class ReconstructionAttachment : LayerBacking
{
    public string? Prompt { get; set; }
    public LayerBacking? Paint { get; set; }
    public PaintBox? PaintSelection { get; set; }
    public bool ShowRegions { get; set; } = true;
    public bool ShowPoints { get; set; } = true;
    public bool ShowLattice { get; set; }

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public bool Visible { get; set; } = true;
    public List<LayerEffect> Effects { get; set; } = [];
}
public sealed class LayerEffect
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Kind { get; set; } = "";
    public bool Visible { get; set; } = true;
    public BezierRegion? Shape { get; set; }
    [JsonExtensionData] public Dictionary<string,JsonElement> Settings { get; set; } = [];
    public T Get<T>(string key,T fallback) => Settings.TryGetValue(key,out var value) ? value.Deserialize<T>(Json.Options)! : fallback;
    public void Set<T>(string key,T value) => Settings[key]=JsonSerializer.SerializeToElement(value,Json.Options);
}
public class LayerBacking
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int PixelWidth { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int PixelHeight { get; set; }
    public string Image { get; set; } = "";
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}
public sealed class CastShadowSettings
{
    public int[] LitRgb { get; set; } = [];
    public int[] ShadeRgb { get; set; } = [];
}
public sealed class VectorClip
{
    public int Left { get; set; }
    public int Top { get; set; }
    public BezierRegion Region { get; set; } = new();
}
public sealed class PromptList
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Prompt list";
    public string Text { get; set; } = "";
    public double X { get; set; } = 60;
    public double Y { get; set; } = 60;
    public bool Expanded { get; set; } = true;
    public string[] Prompts => Text.Split('\n').Select(s => string.Join(" ", s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
        .Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}
public sealed class Connection
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string PromptListId { get; set; } = "";
    public string LayerId { get; set; } = "";
}
public sealed class CutLayer
{
    // Display variants change raster fields only; authored geometry stays shared/read-only.
    internal CutLayer DisplayCopy() => (CutLayer)MemberwiseClone();
    public string? RenderHash { get; set; }
    public BezierRegion? Region { get; set; }
    public bool IsUnlabeled { get; set; }
    public OutlineData? OutlineData { get; set; }
    public string? IslandKey { get; set; }
    public int IslandIndex { get; set; }
    public int IslandCount { get; set; }
    public int MergedDetections { get; set; }
    public List<string>? MergedIds { get; set; }
    private string? displayName;
    public string? DisplayName { get => displayName; set => displayName = value == null ? null : LayerNames.Ascii(value); }
    [System.Text.Json.Serialization.JsonIgnore]
    public string Label => DisplayName ?? LayerNames.Ascii(Prompt);
    public string? FolderId { get; set; }
    public string Id { get; set; } = "";
    public string LayerId { get; set; } = "";
    private string layerName = "";
    public string LayerName { get => layerName; set => layerName = LayerNames.Ascii(value); }
    public string Prompt { get; set; } = "";
    public string Status { get; set; } = "";
    public string CacheKey { get; set; } = "";
    public string? Image { get; set; }
    public string? Mask { get; set; }
    public string? RawMask { get; set; }
    public string? OwnershipMask { get; set; }
    public long OriginalPixels { get; set; }
    public long RemovedPixels { get; set; }
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Confidence { get; set; }
    public bool Visible { get; set; } = true;
}
public sealed class CollapseOptions
{
    public const int AlgorithmVersion = 4;
    public bool CollapseSharedSpaces { get; set; }
    public int CollapseIterations { get; set; } = 20;
    public double CollapseSnapDistance { get; set; } = 1;
    public double CollapseMaxMovement { get; set; } = 8;
    public bool CollapseFollowAlpha { get; set; } = true;
    public int LiveFitVersion { get; set; } = 4;
    public double LiveFitSpeed { get; set; } = 1;
    public double LiveFitJoinDistance { get; set; } = 2;
    public double LiveFitSmoothness { get; set; } = .5;
    public double LiveFitRuntimeLimit { get; set; } = 8;
    public bool LiveFitAttractAlpha { get; set; } = true;
    public double LiveFitMaxDisplacement { get; set; }
    public static CollapseOptions From(Document doc)=>new()
    {
        CollapseSharedSpaces=doc.CollapseSharedSpaces,CollapseIterations=doc.CollapseIterations,
        CollapseSnapDistance=doc.CollapseSnapDistance,CollapseMaxMovement=doc.CollapseMaxMovement,
        CollapseFollowAlpha=doc.CollapseFollowAlpha,LiveFitVersion=doc.LiveFitVersion,LiveFitSpeed=doc.LiveFitSpeed,
        LiveFitJoinDistance=doc.LiveFitJoinDistance,LiveFitSmoothness=doc.LiveFitSmoothness,
        LiveFitRuntimeLimit=doc.LiveFitRuntimeLimit,LiveFitAttractAlpha=doc.LiveFitAttractAlpha,
        LiveFitMaxDisplacement=doc.LiveFitMaxDisplacement
    };
}
public sealed class FitIssue
{
    public string Kind { get; set; } = "";
    public List<string> RegionIds { get; set; } = [];
    public string Message { get; set; } = "";
}
public sealed class FitSummary
{
    public int VerticesMoving { get; set; }
    public int SharedBoundaries { get; set; }
    public string Phase { get; set; } = "";
    public List<FitIssue> Issues { get; set; } = [];
    public List<string> Stalled { get; set; } = [];
    public int Tick { get; set; }
}
public sealed class FitRegionPatch
{
    public string Id { get; set; } = "";
    public List<BezierContour> Contours { get; set; } = [];
}
public sealed class FitFrame
{
    public string SessionId { get; set; } = "";
    public int Sequence { get; set; }
    public int Tick { get; set; }
    public string Phase { get; set; } = "";
    public string LayerId { get; set; } = "";
    public int GeometryRevision { get; set; }
    public bool Keyframe { get; set; }
    public FitSummary? Summary { get; set; }
    public List<FitRegionPatch> Regions { get; set; } = [];
    public List<FitIssue> Issues { get; set; } = [];
}
public sealed class FitResult
{
    public string? SessionId { get; set; }
    public int GeometryRevision { get; set; }
    public bool Cancelled { get; set; }
    public bool Noop { get; set; }
    public Document Document { get; set; } = new();
    public CollapseReport? Report { get; set; }
}
public sealed class CollapseReport
{
    public bool WasRun { get; set; }
    public int ChangedRegions { get; set; }
    public double AttemptedDisplacement { get; set; }
    public double? EffectiveMovement { get; set; }
    public Dictionary<string,int> Reasons { get; set; } = [];
    public int Contacts { get; set; }
    public int Unresolved { get; set; }
    public int Iterations { get; set; }
    public int WeldedEdges { get; set; }
    public bool Rollback { get; set; }
    public long OverlapBefore { get; set; }
    public long OverlapAfter { get; set; }
    public long AlphaPixelsRemoved { get; set; }
    public long AlphaPixelsAdded { get; set; }
    public double MaximumDisplacement { get; set; }
    public int VerticesMoving { get; set; }
    public int SharedBoundaries { get; set; }
    public string? Phase { get; set; }
    public List<FitIssue> Issues { get; set; } = [];
}
public sealed class BezierRegion
{
    public string? CollapseSignature { get; set; }
    public CollapseOptions? CollapseSettings { get; set; }
    public string? CleanAlphaHash { get; set; }
    public int? CollapseVersion { get; set; }
    public bool CollapseEvidenceOwnership { get; set; }
    public CollapseReport? CollapseReport { get; set; }
    public List<BezierContour> UncollapsedContours { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public long HistoryRevision { get; internal set; }
    public string? IslandKey { get; set; }
    public int IslandIndex { get; set; }
    public int IslandCount { get; set; }
    public string? PartId { get; set; }
    private string? displayName;
    public string? DisplayName { get => displayName; set => displayName = value == null ? null : LayerNames.Ascii(value); }
    public bool IsUnlabeled { get; set; }
    public bool Deleted { get; set; }
    public string? RawMask { get; set; }
    public double Confidence { get; set; }
    public string SourceFingerprint { get; set; } = "";
    public double Threshold { get; set; }
    public int SamResolution { get; set; } = 1008;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string LayerId { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string CacheKey { get; set; } = "";
    public string? SourceRegionId { get; set; }
    public bool IsAlpha { get; set; }
    [JsonIgnore]
    public bool IsLayerOutline => IsAlpha && (Id.StartsWith("outline:", StringComparison.Ordinal) || IsFillerOutline || IsReconstructionShape);
    [JsonIgnore] public bool IsReconstructionShape => IsAlpha && Id.StartsWith("reconstruction:", StringComparison.Ordinal);
    [JsonIgnore]
    public bool IsFillerOutline => IsAlpha && Id.StartsWith("filler:", StringComparison.Ordinal);
    [JsonIgnore]
    public bool IsEditable => !IsAlpha || IsLayerOutline;
    public bool IsRejected { get; set; }
    public bool Edited { get; set; }
    public int? CalculationVersion { get; set; }
    public int OutlineRadius { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int PushPull { get; set; }
    public double? CurveTolerance { get; set; }
    public int? CurveMaxSpan { get; set; }
    public bool? SplitIslands { get; set; }
    public double? IslandAreaPercent { get; set; }
    public int[]? IslandSeed { get; set; }
    public bool CapHoles { get; set; }
    public int? ArtifactThreshold { get; set; }
    public double? MinIslandAlpha { get; set; }
    public List<BezierContour> Contours { get; set; } = [];
    public List<BezierSpan> TransferredSpans { get; set; } = [];
}
public sealed class BezierSpan
{
    public string? SourceRegionId { get; set; }
    public string SourceVertexId { get; set; } = "";
    public string SourceEndVertexId { get; set; } = "";
    public double StartT { get; set; }
    public double EndT { get; set; }
    public double StartX { get; set; }
    public double StartY { get; set; }
    public double Control1X { get; set; }
    public double Control1Y { get; set; }
    public double Control2X { get; set; }
    public double Control2Y { get; set; }
    public double EndX { get; set; }
    public double EndY { get; set; }
    public string EdgeKind { get; set; } = "cut";
}
public sealed class BezierContour
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DivideRing { get; set; }
    public int FillGroup { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int AlphaBoxBlur { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? BlurScalePercent { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? SurfaceDonorId { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool SampleStrandColor { get; set; }
    public List<BezierVertex> Vertices { get; set; } = [];
}
public sealed record AnchorCommonArea(double Range,double Feather,List<string> Seams);

public sealed class BezierVertex
{
    public string? WeldId { get; set; }
    public string? SeamId { get; set; }
    public bool SeamReverse { get; set; }
    public string? JunctionId { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public double X { get; set; }
    public double Y { get; set; }
    public double InX { get; set; }
    public double InY { get; set; }
    public double OutX { get; set; }
    public double OutY { get; set; }
    public string EdgeKind { get; set; } = "cut";
}
public sealed class OutlineData
{
    public string Hash { get; set; } = "";
    public string Image { get; set; } = "";
    public string Mask { get; set; } = "";
    public string BaseImage { get; set; } = "";
    public string BaseMask { get; set; } = "";
    public string SourceImage { get; set; } = "";
    public int SourceLeft { get; set; }
    public int SourceTop { get; set; }
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Outline { get; set; }
    public double Feather { get; set; }
}
public sealed class PromptPreview
{
    public string? SelectionMask { get; set; }
    public string LayerId { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string CacheKey { get; set; } = "";
    public string Image { get; set; } = "";
    public string Mask { get; set; } = "";
    public bool Found { get; set; }
    public bool Reused { get; set; }
    public double Confidence { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Seconds { get; set; }
}
public sealed class LayerFolder
{
    public List<LayerEffect> Effects { get; set; } = [];
    public bool IsInitialImages { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsRenderGroup { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New folder";
    public string Scope { get; set; } = "Source";
    public string? ParentFolderId { get; set; }
    public string? SourceLayerId { get; set; }
    public bool Visible { get; set; } = true;
}
public static class Json
{
    public static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = false };
    public static string Encode<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Decode<T>(string value) => JsonSerializer.Deserialize<T>(value, Options) ?? throw new InvalidDataException(L.Get("B1Xfkt"));
}
public static class Presets
{
    public static readonly string[] Body = ["left leg", "right leg", "hips", "torso", "left foot", "right foot", "right arm", "right forearm", "left arm", "left forearm", "left hand", "right hand"];
    public static readonly string[] Head = ["left eye", "right eye", "face", "hair", "cat ears"];
}

