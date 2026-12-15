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
    private static AppLanguage? _userOverride = ParseOverride(ReadSavedOverrideSafe());
    [ThreadStatic]
    internal static AppLanguage? OverrideForTests;

    internal static event Action? LanguageChanged;

    internal static AppLanguage Current => OverrideForTests ?? _userOverride ?? Language;

    private static string? ReadSavedOverrideSafe()
    {
        try { return HardwareSettings.AppLanguageOverride; }
        catch { return null; }
    }

    internal static AppLanguage? ParseOverride(string? code)
        => (code ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "ru" => AppLanguage.Russian,
            "en" => AppLanguage.English,
            "zh" or "zh-cn" or "zh-hans" => AppLanguage.Chinese,
            _ => null
        };

    internal static string GetUserLanguageCode()
        => _userOverride switch
        {
            AppLanguage.Russian => "ru",
            AppLanguage.English => "en",
            AppLanguage.Chinese => "zh",
            _ => "auto"
        };

    internal static void SetUserLanguage(string? code)
    {
        string normalized = (code ?? "auto").Trim().ToLowerInvariant() switch
        {
            "ru" => "ru",
            "en" => "en",
            "zh" or "zh-cn" or "zh-hans" => "zh",
            _ => "auto"
        };
        HardwareSettings.AppLanguageOverride = normalized;
        _userOverride = ParseOverride(normalized);
        LanguageChanged?.Invoke();
    }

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
        => Translate(Current, russian, english, chinese);
}
