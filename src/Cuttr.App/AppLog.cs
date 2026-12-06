using System.IO;
using System.Text;

namespace Cuttr.App;

internal static class AppLog
{
    private static readonly object gate = new();
    private static readonly Queue<(long Id, string Text)> recent = new();
    private static long sequence;
    internal static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cuttr", "logs",
        $"cuttr-{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log");
    internal static string? FileError { get; private set; }

    internal static void Write(string source, string message)
    {
        lock (gate)
        {
            var text = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}] [{source}] {message}{Environment.NewLine}";
            recent.Enqueue((++sequence, text));
            while (recent.Count > 10000) recent.Dequeue();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.AppendAllText(FilePath, text, new UTF8Encoding(false));
                FileError = null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { FileError = error.Message; } // Diagnostics must never break the operation being logged.
        }
    }

    internal static (long Cursor, string Text) ReadAfter(long cursor)
    {
        lock (gate)
        {
            var text = new StringBuilder();
            if (recent.TryPeek(out var first) && cursor > 0 && cursor < first.Id - 1)
                text.AppendLine("[Earlier entries are available in the session log file.]");
            foreach (var entry in recent) if (entry.Id > cursor) text.Append(entry.Text);
            return (sequence, text.ToString());
        }
    }

    internal static void SaveCopy(string destination)
    {
        lock(gate)
        {
            if(FileError is {} error)throw new IOException(error);
            if(!Path.GetFullPath(destination).Equals(FilePath,StringComparison.OrdinalIgnoreCase))
                File.Copy(FilePath,destination,true);
        }
    }
}
