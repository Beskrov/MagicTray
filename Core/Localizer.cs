using System.Globalization;

namespace MagicTray;

internal enum AppLanguage
{
    English,
    Russian,
    Chinese
}

internal static class L
{
    private static readonly AppLanguage Language = Detect(CultureInfo.CurrentUICulture);
    [ThreadStatic]
    internal static AppLanguage? OverrideForTests;

    internal static AppLanguage Detect(CultureInfo culture) => culture.TwoLetterISOLanguageName.ToLowerInvariant() switch
    {
        "ru" => AppLanguage.Russian,
        "zh" => AppLanguage.Chinese,
        _ => AppLanguage.English
    };

    internal static string Translate(AppLanguage language, string russian, string english, string? chinese = null) => language switch
    {
        AppLanguage.Russian => russian,
        AppLanguage.Chinese => string.IsNullOrEmpty(chinese) ? english : chinese,
        _ => english
    };

    internal static string T(string russian, string english, string? chinese = null)
        => Translate(OverrideForTests ?? Language, russian, english, chinese);
}
