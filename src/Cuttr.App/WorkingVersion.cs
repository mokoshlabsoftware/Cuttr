using System.IO;
using System.Text.RegularExpressions;

namespace Cuttr.App;

internal static class WorkingVersion
{
    internal static readonly string History = LoadHistory();
    internal static readonly string Number = Version.Parse(Regex.Match(History,
        @"^## (\d+\.\d+\.\d+\.\d+) \(\d{4}-\d{2}-\d{2}\)\r?$", RegexOptions.Multiline).Groups[1].Value).ToString();
    internal static string DisplayHistory => Regex.Replace(History[History.IndexOf("## ", StringComparison.Ordinal)..],
        @"^(?:## |(-) )", m => m.Groups[1].Success ? "• " : "", RegexOptions.Multiline).TrimEnd();
    internal static string Identity => $"Cuttr {Number}";

    private static string LoadHistory()
    {
        using var stream = typeof(WorkingVersion).Assembly.GetManifestResourceStream("Cuttr.ChangeLog")
            ?? throw new InvalidDataException("Missing embedded change log.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
