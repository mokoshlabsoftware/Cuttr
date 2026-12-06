using System.IO;
using System.Text.Json;

namespace Cuttr.App;

internal sealed class RecentFiles
{
    internal const int Limit = 10;
    internal static string SettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cuttr", "recent-files.json");
    private readonly string? settingsPath;
    private readonly List<string> paths = [];
    internal IReadOnlyList<string> Paths => paths.AsReadOnly();

    internal RecentFiles(string? settingsPath)
    {
        this.settingsPath = settingsPath;
        if (settingsPath == null || !File.Exists(settingsPath)) return;
        try
        {
            foreach (var path in JsonSerializer.Deserialize<string?[]>(File.ReadAllText(settingsPath)) ?? [])
            {
                var normalized = Normalize(path);
                if (normalized != null && !paths.Contains(normalized, StringComparer.OrdinalIgnoreCase)) paths.Add(normalized);
                if (paths.Count == Limit) break;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { App.LogException(error, "Loading recent files"); }
    }

    private static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var fullPath = Path.GetFullPath(path);
            return Path.GetExtension(fullPath).ToLowerInvariant() is ".cuttr" or ".psd" or ".psb" ? fullPath : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { return null; }
    }

    internal void Remember(string path)
    {
        var normalized = Normalize(path);
        if (normalized == null) return;
        paths.RemoveAll(value => string.Equals(value, normalized, StringComparison.OrdinalIgnoreCase));
        paths.Insert(0, normalized);
        if (paths.Count > Limit) paths.RemoveRange(Limit, paths.Count - Limit);
        Save();
    }

    internal void Clear() { paths.Clear(); Save(); }

    private void Save()
    {
        if (settingsPath == null) return;
        try { Preferences.WriteAtomic(settingsPath, JsonSerializer.Serialize(paths)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { App.LogException(error, "Saving recent files"); }
    }
}
