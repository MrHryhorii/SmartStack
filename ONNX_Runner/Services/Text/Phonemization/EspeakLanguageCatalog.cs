using Lingua;

namespace ONNX_Runner.Services.Text.Phonemization;

/// <summary>Language identities from the installed Lingua version; native voice availability is checked at startup.</summary>
internal static class EspeakLanguageCatalog
{
    private static readonly Dictionary<string, Language> EspeakToLinguaBase = BuildMappings();

    private static Dictionary<string, Language> BuildMappings()
    {
        var mappings = new Dictionary<string, Language>(StringComparer.OrdinalIgnoreCase);

        foreach (Language language in Enum.GetValues<Language>())
        {
            if (language == Language.Unknown) continue;

            IsoCode6391 shortCode = language.IsoCode6391();
            IsoCode6393 longCode = language.IsoCode6393();

            if (shortCode != IsoCode6391.None)
                mappings.TryAdd(shortCode.ToString(), language);
            if (longCode != IsoCode6393.None)
                mappings.TryAdd(longCode.ToString(), language);
        }

        // These are coarse detector bridges, not interchangeable pronunciation languages.
        // Lingua currently has only Chinese, Armenian, and Greek models for these groups.
        // Prefer any exact ISO identity introduced by a future Lingua version.
        mappings.TryAdd("cmn", Language.Chinese);
        mappings.TryAdd("yue", Language.Chinese);
        mappings.TryAdd("hak", Language.Chinese);
        mappings.TryAdd("hyw", Language.Armenian);
        mappings.TryAdd("grc", Language.Greek);

        return mappings;
    }

    internal static bool TryGetLanguage(string code, out Language language) =>
        EspeakToLinguaBase.TryGetValue(code, out language);

    /// <summary>Returns only the other standard ISO identifier for the same language, never a coarse bridge.</summary>
    internal static string? GetIsoAlternative(string code)
    {
        if (!TryGetLanguage(code, out Language language)) return null;

        IsoCode6391 shortCode = language.IsoCode6391();
        IsoCode6393 longCode = language.IsoCode6393();
        if (shortCode == IsoCode6391.None || longCode == IsoCode6393.None) return null;

        string shortName = shortCode.ToString();
        string longName = longCode.ToString();
        if (code.Equals(shortName, StringComparison.OrdinalIgnoreCase))
            return longName.ToLowerInvariant();
        if (code.Equals(longName, StringComparison.OrdinalIgnoreCase))
            return shortName.ToLowerInvariant();

        // A recognized coarse bridge (e.g. grc -> Greek) is not an ISO synonym.
        return null;
    }
}
