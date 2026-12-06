using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cuttr.App;

public sealed class PromptPreset
{
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
    public int Count => new PromptList { Text = Text }.Prompts.Length;
}

public sealed class PromptCollection
{
    [System.Text.Json.Serialization.JsonRequired]
    public string Format { get; set; } = "cuttr-prompt-collection";
    [System.Text.Json.Serialization.JsonRequired]
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "";
    public List<PromptPreset> Lists { get; set; } = [];
}

/// <summary>Portable text-only presets. Library filenames never use user-supplied names.</summary>
public sealed class PromptCollectionStore(string directory)
{
    public static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cuttr", "prompt-collections");
    private const long MaxBytes = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new(Json.Options)
    {
        WriteIndented = true,
        IgnoreReadOnlyProperties = true
    };

    public static void Validate(PromptCollection collection)
    {
        if (collection.Format != "cuttr-prompt-collection" || collection.Version != 1)
            throw new InvalidDataException(L.Get("AECTet"));
        if (string.IsNullOrWhiteSpace(collection.Name) || collection.Name.Length > 200)
            throw new InvalidDataException(L.Get("CsLa8N"));
        if (collection.Lists == null || collection.Lists.Count is < 1 or > 500)
            throw new InvalidDataException(L.Get("EOS4Ed"));
        foreach (var list in collection.Lists)
            if (list == null || string.IsNullOrWhiteSpace(list.Name) || list.Name.Length > 200 || list.Text == null || list.Text.Length > 100_000 || list.Count == 0)
                throw new InvalidDataException(L.Get("AiFmFj"));
    }

    public static PromptCollection Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes) throw new InvalidDataException(L.Get("DWmwJ0"));
        var collection = JsonSerializer.Deserialize<PromptCollection>(stream, Options) ?? throw new InvalidDataException(L.Get("APaXW9"));
        Validate(collection);
        return collection;
    }

    public static void Write(string path, PromptCollection collection)
    {
        Validate(collection);
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(collection, Options));
        if (bytes.Length > MaxBytes) throw new InvalidDataException(L.Get("DWmwJ0"));
        path = Path.GetFullPath(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(true); }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public void Remember(PromptCollection collection)
    {
        Validate(collection);
        Directory.CreateDirectory(directory);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(collection, Options))));
        Write(Path.Combine(directory, hash + ".cuttr-prompts"), collection);
    }

    public List<PromptCollection> Load(out int skipped)
    {
        var result = new List<PromptCollection>(); skipped = 0;
        if (!Directory.Exists(directory)) return result;
        foreach (var file in Directory.EnumerateFiles(directory, "*.cuttr-prompts"))
            try { result.Add(Read(file)); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or NotSupportedException) { skipped++; }
        return result.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static PromptCollection Starter => new()
    {
        Name = "Character parts",
        Lists = [new() { Name = "Body parts", Text = string.Join('\n', Presets.Body) }, new() { Name = "Head details", Text = string.Join('\n', Presets.Head) }]
    };
}
