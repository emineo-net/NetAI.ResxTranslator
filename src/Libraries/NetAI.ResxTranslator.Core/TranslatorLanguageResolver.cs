using System.Collections.Concurrent;
using System.Globalization;
using NetAI.ResxTranslator.Core.Config;

namespace NetAI.ResxTranslator.Core;

/// <summary>
///     Validiert und normalisiert die Sprach-Einstellungen aus aitranssettings.json.
///     Ersetzt ProjectResxAnalyzer.DetermineDefaultLanguage / DetermineSupportedLanguages,
///     die bisher die .csproj gelesen haben.
/// </summary>
public static class TranslatorLanguageResolver
{
    public const string FallbackLanguage = "en";

    /// <summary>Windows-LCID für „keine vordefinierte Kultur“ (LOCALE_CUSTOM_UNSPECIFIED).</summary>
    private const int CustomUnspecifiedLcid = 0x1000;

    private static readonly HashSet<string> PredefinedCultures = new(
        CultureInfo.GetCultures(CultureTypes.AllCultures).Select(c => c.Name).Where(n => n.Length > 0),
        StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, bool> ValidityCache = new(StringComparer.OrdinalIgnoreCase);

    public static string ResolveDefault(string? configured, Action<string>? logInfo = null)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            logInfo.Info($"No 'translator.defaultLanguage' in {AiSettingsLoader.FileName} - using '{FallbackLanguage}'.");
            return FallbackLanguage;
        }

        var value = configured!.Trim();
        if (IsValidCultureCode(value))
        {
            return value;
        }

        logInfo.Warning($"Invalid 'translator.defaultLanguage' '{value}' in {AiSettingsLoader.FileName} - using '{FallbackLanguage}'.");
        return FallbackLanguage;
    }

    public static List<string> ResolveSupported(IEnumerable<string>? configured, Action<string>? logInfo = null)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Toleranz: "de, fr" in einem einzelnen Eintrag wird ebenfalls akzeptiert
        foreach (var code in (configured ?? Enumerable.Empty<string>())
                 .SelectMany(entry => (entry ?? string.Empty).Split(','))
                 .Select(part => part.Trim())
                 .Where(code => code.Length > 0))
        {
            if (!IsValidCultureCode(code))
            {
                logInfo.Warning($"Invalid language code '{code}' in 'translator.supportedLanguages' ignored.");
                continue;
            }

            if (seen.Add(code))
            {
                result.Add(code);
            }
        }

        if (result.Count == 0)
        {
            logInfo.Warning(
                $"No valid languages in 'translator.supportedLanguages' in {AiSettingsLoader.FileName} - only existing .resx files will be completed.");
        }

        return result;
    }

    /// <summary>
    ///     Prüft, ob <paramref name="cultureCode" /> eine echte Kultur bezeichnet.
    ///     Unter ICU (.NET Core, also auch <c>dotnet build</c>) liefert <see cref="CultureInfo.GetCultureInfo(string)" />
    ///     für jeden wohlgeformten Tag eine Kultur (z. B. "xx", "UI") – sonst würde etwa <c>Strings.UI.resx</c> als
    ///     Sprachdatei „UI“ erkannt. Akzeptiert werden daher nur Kulturen mit echter LCID oder deren Kultur bzw.
    ///     ein Parent vordefiniert ist (deckt auch Aliase wie "zh-CN" ab).
    /// </summary>
    public static bool IsValidCultureCode(string? cultureCode)
    {
        if (string.IsNullOrWhiteSpace(cultureCode))
        {
            return false;
        }

        return ValidityCache.GetOrAdd(cultureCode!, IsPredefinedCulture);
    }

    private static bool IsPredefinedCulture(string cultureCode)
    {
        if (PredefinedCultures.Contains(cultureCode))
        {
            return true;
        }

        CultureInfo culture;
        try
        {
            culture = CultureInfo.GetCultureInfo(cultureCode);
        }
        catch (CultureNotFoundException)
        {
            return false;
        }

        // Ohne Kulturdaten (Invariant-Globalization) ist die Liste leer – dann genügt, dass die Kultur existiert.
        if (PredefinedCultures.Count == 0 || culture.LCID != CustomUnspecifiedLcid)
        {
            return true;
        }

        for (; culture.Name.Length > 0; culture = culture.Parent)
        {
            if (PredefinedCultures.Contains(culture.Name))
            {
                return true;
            }
        }

        return false;
    }
}
