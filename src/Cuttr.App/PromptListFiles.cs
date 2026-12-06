using System.IO;
using System.Text;

namespace Cuttr.App;

internal static class PromptListFiles
{
    internal static string Filter => L.Get("Cpjjcx");

    internal static PromptPreset Read(string path)
    {
        if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
        {
            var collection = PromptCollectionStore.Read(path);
            if (collection.Lists.Count != 1)
                throw new InvalidDataException(L.Get("EUF4dQ"));
            return collection.Lists[0];
        }
        using var stream = File.OpenRead(path);
        if (stream.Length > 4 * 1024 * 1024) throw new InvalidDataException(L.Get("AmwEPM"));
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        var preset = new PromptPreset { Name = Path.GetFileNameWithoutExtension(path), Text = reader.ReadToEnd() };
        PromptCollectionStore.Validate(Collection(preset));
        return preset;
    }

    private static PromptCollection Collection(PromptPreset preset) => new()
    {
        Name = preset.Name,
        Lists = [new() { Name = preset.Name, Text = preset.Text }]
    };

    internal static void Write(string path, PromptPreset preset)
    {
        var collection = Collection(preset);
        if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
        {
            PromptCollectionStore.Write(path, collection);
            return;
        }
        PromptCollectionStore.Validate(collection);
        path = Path.GetFullPath(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = Encoding.UTF8.GetBytes(preset.Text);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(true); }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
