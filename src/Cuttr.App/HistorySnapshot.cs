using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Cuttr.App;

// Each checkpoint owns immutable geometry blobs. Unchanged geometry is shared
// across checkpoints; only edited regions are serialized/compressed again.
internal sealed record HistorySnapshot(byte[] State, IReadOnlyList<byte[]> Geometry)
{
    internal static readonly HistorySnapshot Empty = new([], []);
    internal long Length => State.LongLength + Geometry.Sum(g => g.LongLength);
    internal bool SequenceEqual(HistorySnapshot other) => State.SequenceEqual(other.State) &&
        Geometry.Count == other.Geometry.Count && Geometry.Zip(other.Geometry).All(pair => pair.First.SequenceEqual(pair.Second));
}

internal static class HistoryCodec
{
    private sealed record GeometryData(List<BezierContour> Contours, List<BezierSpan> TransferredSpans, List<BezierContour> UncollapsedContours);
    private sealed record CachedGeometry(long Revision, byte[] Bytes);
    private static readonly ConditionalWeakTable<BezierRegion, CachedGeometry> geometryCache = new();
    private static readonly JsonSerializerOptions metadataOptions = CreateMetadataOptions();
    private static JsonSerializerOptions CreateMetadataOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type != typeof(BezierRegion)) return;
            foreach (var property in info.Properties.Where(p => p.Name is "contours" or "transferredSpans" or "uncollapsedContours").ToArray())
                info.Properties.Remove(property);
        });
        return new(Json.Options) { TypeInfoResolver = resolver };
    }
    private static byte[] Compress<T>(T value, JsonSerializerOptions options)
    {
        using var stream = new MemoryStream();
        using (var compressed = new BrotliStream(stream, CompressionLevel.Fastest, true)) JsonSerializer.Serialize(compressed, value, options);
        return stream.ToArray();
    }
    private static T Decode<T>(byte[] bytes, JsonSerializerOptions options)
    {
        using var stream = new MemoryStream(bytes);
        using var compressed = new BrotliStream(stream, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<T>(compressed, options) ?? throw new InvalidDataException("Invalid undo checkpoint.");
    }
    internal static HistorySnapshot Capture(Document? document)
    {
        var blobs = new List<byte[]>();
        var options = new JsonSerializerOptions(Json.Options);
        options.Converters.Add(new RegionConverter(blobs));
        return new(Compress(document, options), blobs);
    }
    internal static Document Restore(HistorySnapshot snapshot)
    {
        var options = new JsonSerializerOptions(Json.Options);
        options.Converters.Add(new RegionConverter(snapshot.Geometry.ToList()));
        return Decode<Document>(snapshot.State, options);
    }
    private sealed class RegionConverter(List<byte[]> blobs) : JsonConverter<BezierRegion>
    {
        public override void Write(Utf8JsonWriter writer, BezierRegion value, JsonSerializerOptions options)
        {
            if (!geometryCache.TryGetValue(value, out var cached) || cached.Revision != value.HistoryRevision)
            {
                using var timing = UiPerformance.Measure("history geometry capture");
                cached = new(value.HistoryRevision, Compress(new GeometryData(value.Contours, value.TransferredSpans, value.UncollapsedContours), Json.Options));
                geometryCache.Remove(value); geometryCache.Add(value, cached);
            }
            int index = blobs.IndexOf(cached.Bytes);
            if (index < 0) { index = blobs.Count; blobs.Add(cached.Bytes); }
            writer.WriteStartObject();
            writer.WritePropertyName("region"); JsonSerializer.Serialize(writer, value, metadataOptions);
            writer.WriteNumber("geometry", index); writer.WriteEndObject();
        }
        public override BezierRegion Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var json = JsonDocument.ParseValue(ref reader);
            var region = json.RootElement.GetProperty("region").Deserialize<BezierRegion>(Json.Options)!;
            var bytes = blobs[json.RootElement.GetProperty("geometry").GetInt32()];
            var data = Decode<GeometryData>(bytes, Json.Options);
            region.Contours = data.Contours; region.TransferredSpans = data.TransferredSpans;
            region.UncollapsedContours = data.UncollapsedContours;
            geometryCache.Add(region, new(region.HistoryRevision, bytes));
            return region;
        }
    }
}
