using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Cuttr.App;

internal sealed class LocalizationCatalog
{
    private static readonly Regex IdPattern = new("^[A-Za-z0-9]{6}$", RegexOptions.CultureInvariant);
    private static readonly Regex FormatPlaceholderPattern = new(
        @"(?<!\{)\{(?<index>\d+)(?:[^{}]*)\}(?!\})",
        RegexOptions.CultureInvariant);
    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> entries;

    private LocalizationCatalog(Dictionary<string, IReadOnlyDictionary<string, string>> entries)
    {
        this.entries = entries;
    }

    public static LocalizationCatalog LoadEmbedded()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = assembly.GetManifestResourceNames()
            .SingleOrDefault(name => name.EndsWith(".Localization.strings.csv", StringComparison.Ordinal));
        if (resourceName is null)
        {
            throw new InvalidDataException("The embedded localization table was not found.");
        }

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidDataException("The embedded localization table could not be opened.");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return Parse(reader.ReadToEnd());
    }

    public string Get(string id, SupportedLanguage language)
    {
        if (!entries.TryGetValue(id, out var translations))
        {
            return $"\u27E6{id}\u27E7";
        }

        if (translations.TryGetValue(language.CsvColumnName, out var translated)
            && !string.IsNullOrWhiteSpace(translated))
        {
            return translated;
        }

        if (translations.TryGetValue("English", out var english)
            && !string.IsNullOrWhiteSpace(english))
        {
            return english;
        }

        return $"\u27E6{id}\u27E7";
    }

    private static LocalizationCatalog Parse(string csv)
    {
        var rows = CsvParser.Parse(csv);
        if (rows.Count == 0)
        {
            throw new InvalidDataException("The localization table is empty.");
        }

        string[] expectedHeaders = ["ID", "Context", "English", "Polish", "ChineseSimplified", "ChineseTraditional", "Japanese", "Korean", "French"];
        if (!rows[0].Select(s => s.TrimStart('\uFEFF')).SequenceEqual(expectedHeaders))
            throw new InvalidDataException("The localization table must use the exact nine-column header.");
        var headers = rows[0]
            .Select((header, index) => (Name: header.TrimStart('\uFEFF').Trim(), Index: index))
            .ToDictionary(item => item.Name, item => item.Index, StringComparer.Ordinal);
        foreach (var required in new[] { "ID", "Context", "English" })
        {
            if (!headers.ContainsKey(required))
            {
                throw new InvalidDataException($"The localization table is missing the '{required}' column.");
            }
        }

        foreach (var language in SupportedLanguages.All)
        {
            if (!headers.ContainsKey(language.CsvColumnName))
            {
                throw new InvalidDataException(
                    $"The localization table is missing the '{language.CsvColumnName}' language column.");
            }
        }

        var result = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        for (var rowIndex = 1; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            if (row.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            if (row.Count != headers.Count)
            {
                throw new InvalidDataException(
                    $"Localization row {rowIndex + 1} has {row.Count} columns; expected {headers.Count}.");
            }

            var id = ReadCell(row, headers["ID"]).Trim();
            if (!IdPattern.IsMatch(id))
            {
                throw new InvalidDataException(
                    $"Localization row {rowIndex + 1} has invalid ID '{id}'. IDs must use six ASCII letters or digits.");
            }

            if (result.ContainsKey(id))
            {
                throw new InvalidDataException($"Localization ID '{id}' is duplicated.");
            }

            var context = ReadCell(row, headers["Context"]);
            if (string.IsNullOrWhiteSpace(context))
            {
                throw new InvalidDataException($"Localization ID '{id}' has no translator context.");
            }

            var translations = SupportedLanguages.All.ToDictionary(
                language => language.CsvColumnName,
                language => ReadCell(row, headers[language.CsvColumnName]),
                StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(translations["English"]))
            {
                throw new InvalidDataException($"Localization ID '{id}' has no English fallback.");
            }

            ValidateFormatPlaceholders(id, translations);
            result.Add(id, translations);
        }

        return new LocalizationCatalog(result);
    }

    private static void ValidateFormatPlaceholders(
        string id,
        IReadOnlyDictionary<string, string> translations)
    {
        var english = translations["English"];
        var englishIndices = GetFormatPlaceholderIndices(english);
        ValidateCompositeFormat(id, "English", english, englishIndices);

        foreach (var language in SupportedLanguages.All.Where(language => language.CsvColumnName != "English"))
        {
            var translated = translations[language.CsvColumnName];
            if (string.IsNullOrWhiteSpace(translated))
            {
                continue;
            }

            var translatedIndices = GetFormatPlaceholderIndices(translated);
            ValidateCompositeFormat(id, language.CsvColumnName, translated, translatedIndices);
            if (!englishIndices.SequenceEqual(translatedIndices))
            {
                throw new InvalidDataException(
                    $"Localization ID '{id}' has different format placeholders in English and {language.CsvColumnName}.");
            }
        }
    }

    private static int[] GetFormatPlaceholderIndices(string value) =>
        FormatPlaceholderPattern.Matches(value)
            .Select(match => int.Parse(match.Groups["index"].Value, CultureInfo.InvariantCulture))
            .Distinct()
            .Order()
            .ToArray();

    private static void ValidateCompositeFormat(
        string id,
        string language,
        string value,
        IReadOnlyList<int> placeholderIndices)
    {
        var argumentCount = placeholderIndices.Count == 0 ? 0 : placeholderIndices[^1] + 1;
        var arguments = Enumerable.Repeat<object?>(0, argumentCount).ToArray();
        try
        {
            string.Format(CultureInfo.InvariantCulture, value, arguments);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException(
                $"Localization ID '{id}' has an invalid {language} format string.",
                ex);
        }
    }

    private static string ReadCell(IReadOnlyList<string> row, int index) =>
        index >= 0 && index < row.Count ? row[index] : string.Empty;

    private static class CsvParser
    {
        public static List<List<string>> Parse(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            var inQuotes = false;

            for (var index = 0; index < text.Length; index++)
            {
                var current = text[index];
                if (inQuotes)
                {
                    if (current == '"')
                    {
                        if (index + 1 < text.Length && text[index + 1] == '"')
                        {
                            field.Append('"');
                            index++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        field.Append(current);
                    }

                    continue;
                }

                switch (current)
                {
                    case '"' when field.Length == 0:
                        inQuotes = true;
                        break;
                    case ',':
                        row.Add(field.ToString());
                        field.Clear();
                        break;
                    case '\r':
                        if (index + 1 < text.Length && text[index + 1] == '\n')
                        {
                            index++;
                        }

                        row = CompleteRow(rows, row, field);
                        break;
                    case '\n':
                        row = CompleteRow(rows, row, field);
                        break;
                    default:
                        field.Append(current);
                        break;
                }
            }

            if (inQuotes)
            {
                throw new InvalidDataException("The localization table contains an unterminated quoted field.");
            }

            if (field.Length > 0 || row.Count > 0)
            {
                CompleteRow(rows, row, field);
            }

            return rows;
        }

        private static List<string> CompleteRow(
            List<List<string>> rows,
            List<string> row,
            StringBuilder field)
        {
            row.Add(field.ToString());
            field.Clear();
            rows.Add(row);
            return [];
        }
    }
}

