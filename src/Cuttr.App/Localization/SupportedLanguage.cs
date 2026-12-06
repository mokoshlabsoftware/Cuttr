using System.Globalization;

namespace Cuttr.App;

internal sealed record SupportedLanguage(
    string CultureName,
    string CsvColumnName,
    string NativeName)
{
    public CultureInfo Culture => CultureInfo.GetCultureInfo(CultureName);
}

internal static class SupportedLanguages
{
    public const string DefaultCultureName = "en-US";

    public static IReadOnlyList<SupportedLanguage> All { get; } =
    [
        new("en-US", "English", "English"),
        new("pl-PL", "Polish", "Polski"),
        new("zh-Hans", "ChineseSimplified", "\u7B80\u4F53\u4E2D\u6587"),
        new("zh-Hant", "ChineseTraditional", "\u7E41\u9AD4\u4E2D\u6587"),
        new("ja-JP", "Japanese", "\u65E5\u672C\u8A9E"),
        new("ko-KR", "Korean", "\uD55C\uAD6D\uC5B4"),
        new("fr-FR", "French", "Fran\u00E7ais")
    ];

    public static SupportedLanguage Resolve(string? cultureName)
    {
        if (!string.IsNullOrWhiteSpace(cultureName))
        {
            var exact = All.FirstOrDefault(language =>
                string.Equals(language.CultureName, cultureName, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact;
            }

            try
            {
                var requested = CultureInfo.GetCultureInfo(cultureName);
                var neutral = All.FirstOrDefault(language =>
                    string.Equals(
                        language.Culture.TwoLetterISOLanguageName,
                        requested.TwoLetterISOLanguageName,
                        StringComparison.OrdinalIgnoreCase));
                if (neutral is not null)
                {
                    return neutral;
                }
            }
            catch (CultureNotFoundException)
            {
                // Fall through to the stable English default.
            }
        }

        return All[0];
    }
}

