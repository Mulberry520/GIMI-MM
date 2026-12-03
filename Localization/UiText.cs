global using static ModManager.UiText;

using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Resources;
using System.Windows;

namespace ModManager;

internal static class UiText
{
    public const string Chinese = "zh-CN";
    public const string English = "en";
    public const string SystemLanguage = "System";

    private static readonly ResourceManager Strings = new("ModManager.Localization.Strings", typeof(UiText).Assembly);
    private static volatile CultureInfo culture = ResolveLanguage(SystemLanguage);
    private static ResourceDictionary? interfaceStrings;

    public static string LanguageCode => culture.Name;
    public static StringComparer DisplayNameComparer => StringComparer.Create(culture, ignoreCase: true);
    public static string NormalizeLanguagePreference(string? language) =>
        language is English or Chinese ? language : SystemLanguage;

    private static CultureInfo ResolveLanguage(string? preference)
    {
        var supportedLanguage = NormalizeLanguagePreference(preference);
        if (supportedLanguage == SystemLanguage)
            supportedLanguage = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? Chinese : English;
        return CultureInfo.GetCultureInfo(supportedLanguage);
    }

    public static string TextFor(string key) => Get(key, culture);
    public static string TextFor(string key, string fallback) => Strings.GetString(key, culture) ?? fallback;
    public static string FormatText(string key, params object?[] arguments)
    {
        var current = culture;
        try
        {
            return string.Format(current, Get(key, current), arguments);
        }
        catch (FormatException)
        {
            Trace.TraceWarning("Invalid format for localization key '{0}' in '{1}'.", key, current.Name);
            var english = Get(key, CultureInfo.InvariantCulture);
            if (current.Name == English)
                return english;

            try { return string.Format(CultureInfo.InvariantCulture, english, arguments); }
            catch (FormatException) { return english; }
        }
    }

    public static string Get(string key, string language) => Get(key, CultureInfo.GetCultureInfo(language));

    private static string Get(string key, CultureInfo language) => Strings.GetString(key, language) ?? key;

    public static void ApplyLanguage(string? language)
    {
        var selected = ResolveLanguage(language);
        culture = selected;
        if (Application.Current is not { } app)
            return;

        var dictionary = new ResourceDictionary();
        var baseStrings = Strings.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)!;
        foreach (DictionaryEntry entry in baseStrings)
        {
            var key = (string)entry.Key;
            dictionary.Add("Loc." + key, Get(key, selected));
        }

        var dictionaries = app.Resources.MergedDictionaries;
        var previous = interfaceStrings is null ? -1 : dictionaries.IndexOf(interfaceStrings);
        if (previous < 0)
            dictionaries.Add(dictionary);
        else
            dictionaries[previous] = dictionary;
        interfaceStrings = dictionary;
    }
}
