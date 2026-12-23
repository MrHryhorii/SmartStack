using Lingua;

namespace ONNX_Runner.Services.Text.Phonemization;

/// <summary>
/// Translates validated eSpeak voice codes to Lingua languages and remembers the actual
/// selected native voice for each detector candidate.
/// </summary>
public class EspeakLinguaMapper
{
    private readonly Dictionary<Language, string> _linguaToEspeak = [];

    /// <summary>Builds ordered unique candidates from validated voice codes, retaining the first code for each language.</summary>
    public Language[] BuildLinguaList(IEnumerable<string> espeakCodes)
    {
        _linguaToEspeak.Clear();
        var languages = new List<Language>();

        foreach (string code in espeakCodes)
        {
            string cleanCode = code.Trim().ToLowerInvariant();
            Language? language = GetNormalizedLanguage(cleanCode);

            if (language == null)
            {
                Console.WriteLine($"[WARNING] EspeakLinguaMapper encountered an unknown code: {cleanCode}");
                continue;
            }

            if (_linguaToEspeak.TryAdd(language.Value, cleanCode))
                languages.Add(language.Value);
        }

        return [.. languages];
    }

    /// <summary>Returns the selected native code, not an ISO code reconstructed from the Lingua enum.</summary>
    public string MapBackToEspeak(Language lang, string fallback) =>
        _linguaToEspeak.TryGetValue(lang, out string? espeakCode) ? espeakCode : fallback;

    /// <summary>Resolves the language identity of a base or dialect code, independently of native availability.</summary>
    public Language? GetLinguaLanguage(string espeakCode) =>
        GetNormalizedLanguage(espeakCode.Trim().ToLowerInvariant());

    private static Language? GetNormalizedLanguage(string code)
    {
        if (EspeakLanguageCatalog.TryGetLanguage(code, out Language language)) return language;

        int separator = code.AsSpan().IndexOfAny('-', '_');
        return separator > 0 && EspeakLanguageCatalog.TryGetLanguage(code[..separator], out language)
            ? language
            : null;
    }
}
