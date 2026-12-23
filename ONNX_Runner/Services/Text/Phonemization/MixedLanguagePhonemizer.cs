using ONNX_Runner.Services.Text;
using System.Globalization;
using System.Text;
using Lingua;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Text;
using TextBoundaries = ONNX_Runner.Services.Text.Phonemization.PhonemizerTextBoundaries;

namespace ONNX_Runner.Services.Text.Phonemization;

/// <summary>
/// Advanced NLP (Natural Language Processing) module for handling mixed-language input.
/// It tokenizes text, detects writing scripts (e.g., Latin vs. Cyrillic), and uses 
/// statistical analysis (Lingua) to predict the language of each chunk, allowing the TTS 
/// to switch phonetic rules dynamically (e.g., reading an English quote inside a Ukrainian text).
/// </summary>
public partial class MixedLanguagePhonemizer
{
    /// <summary>Whether this instance loaded Lingua for statistical comparison.</summary>
    public bool UsesStatisticalDetection => _detector != null;

    /// <summary>Distinct recognized candidates after model inclusion and alias deduplication.</summary>
    public IReadOnlyList<string> DetectionLanguages { get; private set; } = Array.Empty<string>();

    // Tokenizer classification is intentionally implemented with a single ReadOnlySpan<char>
    // scan instead of Regex.Matches(). This removes MatchCollection / Match / match.Value
    // allocations from the hot path while keeping structural roles explicit: protected technical
    // spans, silent quote boundaries, soft punctuation, lexical words, and neutral symbols/spaces.
    //
    // Lexical hyphens are accepted only when surrounded by word characters because they are part
    // of the word itself (e.g., "state-of-the-art", "будь-який", Hebrew maqaf compounds).
    // Typographic dashes (figure/en/em/horizontal bar) remain punctuation even without spaces,
    // so constructions such as "word—word" still create a soft language-boundary candidate.

    // Diagnostic collections are immutable-by-contract and cached once for the entire process.
    // Production requests therefore do not allocate tiny List<string> instances for metadata.
    private static readonly IReadOnlyList<string> ForcedLanguageDiagnostic =
        ["Forced by API"];

    private static readonly IReadOnlyList<string> StrongLanguageHintDiagnostic =
        ["strong script-language hint"];

    private static readonly IReadOnlyList<string> ScriptFallbackDiagnostic =
        ["script fallback"];

    private static readonly IReadOnlyList<string> ModelLanguageFallbackDiagnostic =
        ["model language fallback"];

    private static readonly IReadOnlyList<string> ScriptCapabilityRouteDiagnostic =
        ["script capability route"];

    private static readonly IReadOnlyList<string> TechnicalContextDiagnostic =
        ["technical context"];

    private static readonly IReadOnlyList<string> NumericContextDiagnostic =
        ["numeric context"];

    public enum ScriptType
    {
        None,
        Latin,
        Cyrillic,
        Greek,
        Han,
        Hiragana,
        Katakana,
        Hangul,
        Arabic,
        Hebrew,
        Armenian,
        Bengali,
        Devanagari,
        Georgian,
        Gujarati,
        Gurmukhi,
        Odia,
        Tamil,
        Telugu,
        Kannada,
        Malayalam,
        Sinhala,
        Thai,
        Myanmar,
        Other
    }

    // One sentence-wide language verdict used only as context for short sub-phrases.
    // The statistical detector is still allowed to fall back to chunk-level analysis when this
    // verdict is weak, while incompatible writing systems always bypass it.
    internal readonly record struct SentenceLanguageContext(
        Language Language,
        string EspeakCode,
        double Confidence);

    // One semantic sentence owns this request-local state across audio and raw-IPA splits.
    // Source memory is retained without copying; statistical analysis remains lazy and cached.
    internal sealed class SentenceAnalysis(ReadOnlyMemory<char> text, bool insideQuote = false)
    {
        internal ReadOnlyMemory<char>? PendingText = text;
        internal SentenceLanguageContext Context = new(Language.Unknown, string.Empty, 0);
        internal bool InsideQuote = insideQuote;
        internal TextChunk? PreviousSpeechContext;
    }

    private readonly LanguageDetector? _detector;
    private readonly EspeakLinguaMapper _mapper;
    private readonly string _modelEspeakCode;

    /// <summary>
    /// Pre-split segments of the loaded model's eSpeak code (cached at startup to prevent allocations in hot loops).
    /// </summary>
    private readonly string[] _modelEspeakParts;

    private readonly Language? _modelLinguaLang;

    // Primary writing system of the loaded model language. This is cached once and used only
    // to gate the short-text bonus toward the model language. Sentence-wide context now carries
    // its own detected language and performs an independent script-compatibility check.
    private readonly ScriptType _modelScript;

    // Cache for dynamic bonus multiplier settings
    private readonly double _maxBonus;
    private readonly int _minLimit;
    private readonly int _maxLimit;
    private readonly int _foreignValidationMaxLetters;

    // Cache for sentence-context override settings
    private readonly double _overrideThreshold;
    private readonly int _minSentenceLength;

    // Local Lingua evidence is authoritative only when the winner meets the configured
    // confidence and runner-up margin. Ambiguous tiny fragments can still
    // inherit sentence/model context; convincing short foreign inserts are protected from it.
    private readonly double _localWinnerProbabilityFloor;
    private readonly double _localWinnerMarginFloor;
    private readonly double _reliabilityProbabilityThreshold;

    private readonly TextChunker _textChunker;
    private readonly TextChunkerRules _rules;

    // logger
    private readonly ILogger<MixedLanguagePhonemizer> _logger;

    /// <summary>Prepares shared text rules, model/script routing, and Lingua only when at least two recognized candidates exist.</summary>
    public MixedLanguagePhonemizer(
        PhonemizerSettings settings,
        string modelEspeakCode,
        ILogger<MixedLanguagePhonemizer> logger,
        TextChunker? textChunker = null,
        Func<string, bool>? isVoiceAvailable = null)
    {
        settings ??= new PhonemizerSettings();
        _logger = logger;
        _textChunker = textChunker ?? new TextChunker(new ChunkerSettings());
        _rules = _textChunker.Rules;

        _mapper = new EspeakLinguaMapper();

        // Store the full eSpeak dialect code (e.g., "en-gb-x-rp", "pt-br")
        _modelEspeakCode = modelEspeakCode.Trim().ToLowerInvariant();

        // Pre-cache model code segments once to optimize performance in hot execution paths
        _modelEspeakParts = _modelEspeakCode.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries);

        // SPLIT: Extract the base language family (e.g., "en", "pt") to use with the Lingua library
        // from the already cached segments instead of splitting the same code twice.
        string baseFamily = _modelEspeakParts.Length > 0 ? _modelEspeakParts[0] : _modelEspeakCode;

        // Pass the base code to the mapper to get the strongly-typed Lingua Enum
        _modelLinguaLang = _mapper.GetLinguaLanguage(baseFamily);
        _modelScript = GetPrimaryScriptForLanguage(_modelLinguaLang);

        // Cache tuning once; omitted JSON values use the PhonemizerSettings defaults.
        _maxBonus = settings.MaxBonusMultiplier;
        _minLimit = settings.BonusMinLetterCount;
        _maxLimit = settings.BonusMaxLetterCount;
        _foreignValidationMaxLetters = Math.Max(0, settings.ForeignValidationMaxLetters);
        _overrideThreshold = settings.MixedLanguageOverrideThreshold;
        _minSentenceLength = settings.MinSentenceLengthForOverride;
        _localWinnerProbabilityFloor = settings.LocalWinnerProbabilityFloor;
        _localWinnerMarginFloor = settings.LocalWinnerMarginFloor;
        _reliabilityProbabilityThreshold = settings.ReliabilityProbabilityThreshold;


        // The server supplies the initialized native voice selector. Standalone language
        // tests can construct the detector without loading a native library.
        var linguaLangs = _mapper.BuildLinguaList(ResolveDetectionCodes(settings, isVoiceAvailable));
        DetectionLanguages = Array.AsReadOnly(linguaLangs
            .Select(language => _mapper.MapBackToEspeak(language, _modelEspeakCode))
            .ToArray());

        string candidateList = DetectionLanguages.Count == 0
            ? string.Empty
            : $": {string.Join(", ", DetectionLanguages)}";

        // Statistical comparison needs at least two distinct recognized languages. Script routing
        // and model-language fallback remain available without loading any Lingua models.
        if (linguaLangs.Length < 2)
        {
            Console.WriteLine($"[INFO] {linguaLangs.Length} recognized language candidate(s){candidateList}; using model/script routing without Lingua.");
            return;
        }

        Console.WriteLine($"[INFO] Preloading Lingua language models for {linguaLangs.Length} language(s){candidateList}.");

        _detector = LanguageDetectorBuilder
            .FromLanguages(linguaLangs)
            .WithPreloadedLanguageModels()
            .Build();

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("[INFO] Lingua models loaded successfully.");
        Console.ResetColor();
    }

    // Startup-only validation. The validated codes reach the existing mapper in priority order,
    // so one Lingua language can claim only one eSpeak voice and the model gets the first slot.
    private List<string> ResolveDetectionCodes(PhonemizerSettings settings, Func<string, bool>? isVoiceAvailable)
    {
        var codes = new List<string>();
        var availability = new Dictionary<string, bool>(StringComparer.Ordinal);

        if (IsCandidate(_modelEspeakCode))
            codes.Add(_modelEspeakCode);
        else
            Console.WriteLine($"[INFO] Model language '{_modelEspeakCode}' is not a usable Lingua candidate.");

        if (settings.SupportedLanguages == null) return codes;

        foreach (string? value in settings.SupportedLanguages)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                Warn("Ignoring empty SupportedLanguages entry.");
                continue;
            }

            string requested = value.Trim().ToLowerInvariant().Replace('_', '-');
            if (!IsLanguageCode(requested))
            {
                Warn("Ignoring malformed SupportedLanguages entry.");
                continue;
            }

            string candidate = requested;
            while (!IsCandidate(candidate))
            {
                int separator = candidate.LastIndexOf('-');
                if (separator < 0)
                {
                    candidate = string.Empty;
                    break;
                }
                candidate = candidate[..separator];
            }

            if (candidate.Length == 0)
            {
                Warn($"Ignoring unsupported language code '{requested}': no usable eSpeak and Lingua candidate.");
                continue;
            }

            if (candidate != requested)
                Warn($"Unsupported language code '{requested}'; using '{candidate}' instead.");

            codes.Add(candidate);
        }

        return codes;

        bool IsCandidate(string code)
        {
            if (!IsLanguageCode(code)) return false;
            if (!availability.TryGetValue(code, out bool available))
            {
                available = isVoiceAvailable?.Invoke(code) != false;
                availability.Add(code, available);
            }
            return available && (_mapper.GetLinguaLanguage(code) ??
                _mapper.GetLinguaLanguage(GetBaseFamily(code))) != null;
        }

        static bool IsLanguageCode(string code)
        {
            // Reject malformed or oversized values before passing them to native eSpeak.
            const int MaxVoiceCodeLength = 255;
            if (code.Length is 0 or > MaxVoiceCodeLength || !char.IsAsciiLetter(code[0]) ||
                code[^1] is '-' or '_' || code.Contains("--", StringComparison.Ordinal))
                return false;

            foreach (char c in code)
                if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) return false;
            return true;
        }

        static void Warn(string message)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            try { Console.WriteLine($"[WARNING] {message}"); }
            finally { Console.ResetColor(); }
        }
    }

    /// <summary>
    /// Detects the Unicode script of a word using Unicode scalar values rather than UTF-16
    /// code units. This preserves the allocation-free span path while correctly handling
    /// supplementary-plane letters such as CJK Extension characters.
    /// </summary>
    private static ScriptType DetectScript(ReadOnlySpan<char> word)
    {
        foreach (Rune rune in word.EnumerateRunes())
        {
            if (!TextBoundaries.IsLetterRune(rune))
            {
                continue;
            }

            ScriptType script = DetectScript(rune);
            if (script != ScriptType.Other)
            {
                return script;
            }
        }

        return ScriptType.Other;
    }

    // Returns the Unicode script associated with a single decoded rune.
    private static ScriptType DetectScript(Rune rune)
    {
        int value = rune.Value;

        if (IsInRange(value, 0x0041, 0x005A) ||
            IsInRange(value, 0x0061, 0x007A) ||
            IsInRange(value, 0x00C0, 0x024F) ||
            IsInRange(value, 0x1E00, 0x1EFF) ||
            IsInRange(value, 0xA720, 0xA7FF) ||
            IsInRange(value, 0xAB30, 0xAB6F) ||
            IsInRange(value, 0x10780, 0x107BF) ||
            IsInRange(value, 0x1DF00, 0x1DFFF))
        {
            return ScriptType.Latin;
        }

        if (IsInRange(value, 0x0400, 0x052F) ||
            IsInRange(value, 0x1C80, 0x1C8F) ||
            IsInRange(value, 0x2DE0, 0x2DFF) ||
            IsInRange(value, 0xA640, 0xA69F))
        {
            return ScriptType.Cyrillic;
        }

        if (IsInRange(value, 0x0370, 0x03FF) ||
            IsInRange(value, 0x1F00, 0x1FFF))
        {
            return ScriptType.Greek;
        }

        if (IsInRange(value, 0x0530, 0x058F))
        {
            return ScriptType.Armenian;
        }

        if (IsInRange(value, 0x0900, 0x097F) ||
            IsInRange(value, 0xA8E0, 0xA8FF))
        {
            return ScriptType.Devanagari;
        }

        if (IsInRange(value, 0x0980, 0x09FF))
        {
            return ScriptType.Bengali;
        }

        if (IsInRange(value, 0x0A00, 0x0A7F))
        {
            return ScriptType.Gurmukhi;
        }

        if (IsInRange(value, 0x0A80, 0x0AFF))
        {
            return ScriptType.Gujarati;
        }

        if (IsInRange(value, 0x0B00, 0x0B7F))
        {
            return ScriptType.Odia;
        }

        if (IsInRange(value, 0x0B80, 0x0BFF))
        {
            return ScriptType.Tamil;
        }

        if (IsInRange(value, 0x0C00, 0x0C7F))
        {
            return ScriptType.Telugu;
        }

        if (IsInRange(value, 0x0C80, 0x0CFF))
        {
            return ScriptType.Kannada;
        }

        if (IsInRange(value, 0x0D00, 0x0D7F))
        {
            return ScriptType.Malayalam;
        }

        if (IsInRange(value, 0x0D80, 0x0DFF))
        {
            return ScriptType.Sinhala;
        }

        if (IsInRange(value, 0x0E00, 0x0E7F))
        {
            return ScriptType.Thai;
        }

        if (IsInRange(value, 0x1000, 0x109F) ||
            IsInRange(value, 0xA9E0, 0xA9FF) ||
            IsInRange(value, 0xAA60, 0xAA7F))
        {
            return ScriptType.Myanmar;
        }

        if (IsInRange(value, 0x10A0, 0x10FF) ||
            IsInRange(value, 0x1C90, 0x1CBF) ||
            IsInRange(value, 0x2D00, 0x2D2F))
        {
            return ScriptType.Georgian;
        }

        if (IsInRange(value, 0x3400, 0x4DBF) ||
            IsInRange(value, 0x4E00, 0x9FFF) ||
            IsInRange(value, 0xF900, 0xFAFF) ||
            IsInRange(value, 0x20000, 0x2A6DF) ||
            IsInRange(value, 0x2A700, 0x2B73F) ||
            IsInRange(value, 0x2B740, 0x2B81F) ||
            IsInRange(value, 0x2B820, 0x2CEAF) ||
            IsInRange(value, 0x2CEB0, 0x2EBEF) ||
            IsInRange(value, 0x2F800, 0x2FA1F) ||
            IsInRange(value, 0x30000, 0x323AF))
        {
            return ScriptType.Han;
        }

        if (IsInRange(value, 0x3040, 0x309F) ||
            IsInRange(value, 0x1B001, 0x1B11F))
        {
            return ScriptType.Hiragana;
        }

        if (IsInRange(value, 0x30A0, 0x30FF) ||
            IsInRange(value, 0x31F0, 0x31FF) ||
            IsInRange(value, 0xFF65, 0xFF9F) ||
            value == 0x1B000 ||
            IsInRange(value, 0x1B120, 0x1B12F) ||
            IsInRange(value, 0x1AFF0, 0x1AFFF))
        {
            return ScriptType.Katakana;
        }

        if (IsInRange(value, 0x1100, 0x11FF) ||
            IsInRange(value, 0x3130, 0x318F) ||
            IsInRange(value, 0xA960, 0xA97F) ||
            IsInRange(value, 0xAC00, 0xD7AF) ||
            IsInRange(value, 0xD7B0, 0xD7FF))
        {
            return ScriptType.Hangul;
        }

        if (IsInRange(value, 0x0600, 0x06FF) ||
            IsInRange(value, 0x0750, 0x077F) ||
            IsInRange(value, 0x0870, 0x089F) ||
            IsInRange(value, 0x08A0, 0x08FF) ||
            IsInRange(value, 0xFB50, 0xFDFF) ||
            IsInRange(value, 0xFE70, 0xFEFF) ||
            IsInRange(value, 0x1EE00, 0x1EEFF))
        {
            return ScriptType.Arabic;
        }

        if (IsInRange(value, 0x0590, 0x05FF) ||
            IsInRange(value, 0xFB1D, 0xFB4F))
        {
            return ScriptType.Hebrew;
        }

        return ScriptType.Other;
    }

    // Checks whether a Unicode scalar falls inside an inclusive range.
    private static bool IsInRange(int value, int min, int max)
    {
        return value >= min && value <= max;
    }

    /// <summary>
    /// Determines whether a lexical hyphen is joining two incompatible writing systems.
    /// Letterless fragments are treated as neutral and skipped while looking for the nearest
    /// real scripts, preserving compounds such as COVID-19, B-52, and date-like tokens while
    /// still splitting constructions such as English-123-українська at the script boundary.
    /// </summary>
    private bool ShouldSplitAtLexicalHyphen(ReadOnlySpan<char> word, int hyphenIndex)
    {
        ScriptType leftScript = FindNearestLetterScriptLeft(word, hyphenIndex);
        ScriptType rightScript = FindNearestLetterScriptRight(word, hyphenIndex);

        if (leftScript == ScriptType.None || rightScript == ScriptType.None)
        {
            return false;
        }

        return !AreScriptsCompatible(leftScript, rightScript);
    }

    // Finds the nearest letter script before a lexical hyphen.
    private ScriptType FindNearestLetterScriptLeft(ReadOnlySpan<char> word, int hyphenIndex)
    {
        int segmentEnd = hyphenIndex;

        while (segmentEnd > 0)
        {
            int segmentStart = segmentEnd - 1;

            while (segmentStart >= 0 && !TextBoundaries.IsLexicalHyphen(word[segmentStart], _rules))
            {
                segmentStart--;
            }

            ReadOnlySpan<char> segment = word[(segmentStart + 1)..segmentEnd];
            if (ContainsLetter(segment))
            {
                return DetectScript(segment);
            }

            segmentEnd = segmentStart;
        }

        return ScriptType.None;
    }

    // Finds the nearest letter script after a lexical hyphen.
    private ScriptType FindNearestLetterScriptRight(ReadOnlySpan<char> word, int hyphenIndex)
    {
        int segmentStart = hyphenIndex + 1;

        while (segmentStart < word.Length)
        {
            int segmentEnd = segmentStart;

            while (segmentEnd < word.Length && !TextBoundaries.IsLexicalHyphen(word[segmentEnd], _rules))
            {
                segmentEnd++;
            }

            ReadOnlySpan<char> segment = word[segmentStart..segmentEnd];
            if (ContainsLetter(segment))
            {
                return DetectScript(segment);
            }

            segmentStart = segmentEnd + 1;
        }

        return ScriptType.None;
    }

    // Determines whether adjacent scripts may remain in the same lexical run.
    private static bool AreScriptsCompatible(ScriptType left, ScriptType right)
    {
        if (left == right)
        {
            return true;
        }

        // Hiragana and Katakana are both handled by the Japanese eSpeak frontend and can safely
        // remain in one run. Han is intentionally NOT compatible here: eSpeak's Japanese frontend
        // cannot resolve Kanji readings reliably, so Han must be routed separately through Mandarin.
        return IsJapaneseKanaScript(left) && IsJapaneseKanaScript(right);
    }

    /// <summary>
    /// Returns the primary script associated with the loaded model language.
    /// Languages whose scripts are not represented by ScriptType remain Other, which deliberately
    /// disables script gating instead of making an unsafe assumption.
    /// </summary>
    private static ScriptType GetPrimaryScriptForLanguage(Language? language)
    {
        if (!language.HasValue)
        {
            return ScriptType.None;
        }

        return language.Value switch
        {
            Language.Belarusian or
            Language.Bulgarian or
            Language.Kazakh or
            Language.Macedonian or
            Language.Mongolian or
            Language.Russian or
            Language.Serbian or
            Language.Ukrainian => ScriptType.Cyrillic,

            Language.Greek => ScriptType.Greek,
            Language.Chinese or Language.Japanese => ScriptType.Han,
            Language.Korean => ScriptType.Hangul,
            Language.Arabic or Language.Persian or Language.Urdu => ScriptType.Arabic,
            Language.Hebrew => ScriptType.Hebrew,
            Language.Armenian => ScriptType.Armenian,
            Language.Bengali => ScriptType.Bengali,
            Language.Georgian => ScriptType.Georgian,
            Language.Gujarati => ScriptType.Gujarati,
            Language.Hindi or Language.Marathi => ScriptType.Devanagari,
            Language.Punjabi => ScriptType.Gurmukhi,
            Language.Tamil => ScriptType.Tamil,
            Language.Telugu => ScriptType.Telugu,
            Language.Sinhala => ScriptType.Sinhala,
            Language.Thai => ScriptType.Thai,
            Language.Amharic or Language.Tigrinya => ScriptType.Other,

            // All remaining mapped languages use Latin as their primary script.
            _ => ScriptType.Latin
        };
    }

    /// <summary>
    /// Checks only whether it is safe to favor the loaded model language for this chunk.
    /// A mismatch blocks sentence override and the short-text model-language bonus, then lets the
    /// ordinary detector / letter fallback / script fallback choose the actual language.
    /// </summary>
    private bool IsModelScriptCompatible(ScriptType chunkScript)
    {
        // Unknown/unclassified scripts cannot be compared safely, so preserve existing behavior.
        if (_modelScript is ScriptType.None or ScriptType.Other ||
            chunkScript is ScriptType.None or ScriptType.Other)
        {
            return true;
        }

        // Only Kana can safely use the Japanese eSpeak frontend without an external Kanji G2P
        // dictionary. Han is capability-routed to Mandarin before statistical language detection.
        if (_modelLinguaLang == Language.Japanese)
        {
            return IsJapaneseKanaScript(chunkScript);
        }

        // Serbian is routinely written in both Cyrillic and Latin.
        if (_modelLinguaLang == Language.Serbian)
        {
            return chunkScript is ScriptType.Cyrillic or ScriptType.Latin;
        }

        return chunkScript == _modelScript;
    }

    // Returns true for Hiragana or Katakana.
    private static bool IsJapaneseKanaScript(ScriptType script)
    {
        return script is ScriptType.Hiragana or ScriptType.Katakana;
    }

    // Checks whether the span contains at least one Unicode letter.
    private static bool ContainsLetter(ReadOnlySpan<char> value)
    {
        foreach (Rune rune in value.EnumerateRunes())
        {
            if (TextBoundaries.IsLetterRune(rune))
            {
                return true;
            }
        }

        return false;
    }

    // Extracts the base language family from an eSpeak language code.
    private static string GetBaseFamily(string languageCode)
    {
        int separator = languageCode.AsSpan().IndexOfAny('-', '_');

        return separator >= 0
            ? languageCode[..separator]
            : languageCode;
    }

    // Returns the diagnostic name for a detected script.
    private static string GetScriptName(ScriptType script)
    {
        // Enum.ToString() may allocate. The set is fixed, so return cached string literals instead.
        return script switch
        {
            ScriptType.Latin => "Latin",
            ScriptType.Cyrillic => "Cyrillic",
            ScriptType.Greek => "Greek",
            ScriptType.Han => "Han",
            ScriptType.Hiragana => "Hiragana",
            ScriptType.Katakana => "Katakana",
            ScriptType.Hangul => "Hangul",
            ScriptType.Arabic => "Arabic",
            ScriptType.Hebrew => "Hebrew",
            ScriptType.Armenian => "Armenian",
            ScriptType.Bengali => "Bengali",
            ScriptType.Devanagari => "Devanagari",
            ScriptType.Georgian => "Georgian",
            ScriptType.Gujarati => "Gujarati",
            ScriptType.Gurmukhi => "Gurmukhi",
            ScriptType.Odia => "Odia",
            ScriptType.Tamil => "Tamil",
            ScriptType.Telugu => "Telugu",
            ScriptType.Kannada => "Kannada",
            ScriptType.Malayalam => "Malayalam",
            ScriptType.Sinhala => "Sinhala",
            ScriptType.Thai => "Thai",
            ScriptType.Myanmar => "Myanmar",
            ScriptType.Other => "Other",
            _ => "None"
        };
    }

    // Counts Unicode letters without allocating a normalized copy.
    private static int CountLetters(ReadOnlySpan<char> value)
    {
        int count = 0;

        foreach (Rune rune in value.EnumerateRunes())
        {
            if (TextBoundaries.IsLetterRune(rune))
            {
                count++;
            }
        }

        return count;
    }

    // Counts speakable letters and records the dominant script for a span.
    private static void AnalyzeSpeakableContent(
        ReadOnlySpan<char> value,
        out bool hasLetters,
        out bool hasDecimalDigits)
    {
        hasLetters = false;
        hasDecimalDigits = false;

        foreach (Rune rune in value.EnumerateRunes())
        {
            if (TextBoundaries.IsLetterRune(rune))
            {
                hasLetters = true;

                if (hasDecimalDigits)
                {
                    return;
                }

                continue;
            }

            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.DecimalDigitNumber)
            {
                hasDecimalDigits = true;

                if (hasLetters)
                {
                    return;
                }
            }
        }
    }

    // Protects titles, initials, and dotted abbreviations from becoming independent language chunks.
    // Delegate period ambiguity to the same classifier used for audio sentence boundaries.
    private bool ShouldKeepAbbreviationPeriod(ReadOnlySpan<char> text, int periodIndex)
    {
        return _textChunker.IsIntraSentencePeriod(text, periodIndex);
    }

    // Checks whether a sentence-wide language verdict can safely apply to this script.
    private static bool IsLanguageScriptCompatible(Language language, ScriptType chunkScript)
    {
        if (chunkScript is ScriptType.None or ScriptType.Other)
        {
            return true;
        }

        if (language == Language.Japanese)
        {
            return chunkScript is ScriptType.Han or ScriptType.Hiragana or ScriptType.Katakana;
        }

        if (language == Language.Serbian)
        {
            return chunkScript is ScriptType.Cyrillic or ScriptType.Latin;
        }

        ScriptType languageScript = GetPrimaryScriptForLanguage(language);
        if (languageScript is ScriptType.None or ScriptType.Other)
        {
            return true;
        }

        return languageScript == chunkScript ||
               (IsJapaneseKanaScript(languageScript) && IsJapaneseKanaScript(chunkScript));
    }

    // Estimates the initial token-list capacity for an input length.
    private static int EstimateResultCapacity(int textLength)
    {
        // Most TTS chunks contain several words per TextChunk. A small bounded estimate
        // avoids repeated List<T> growth without reserving excessive memory for long input.
        return Math.Clamp((textLength / 32) + 4, 4, 64);
    }

    // Formats the highest-confidence language candidates for debug diagnostics.
    private static IReadOnlyList<string> BuildTopDiagnostics(
        IEnumerable<KeyValuePair<Language, double>> confidences)
    {
        var rawTop5 = new List<string>(5);

        foreach (var confidence in confidences)
        {
            rawTop5.Add($"{confidence.Key}: {confidence.Value:0.0000}");

            if (rawTop5.Count == 5)
            {
                break;
            }
        }

        return rawTop5;
    }

    /// <summary>
    /// Resolves a client-supplied forced language code against a model's eSpeak dialect code,
    /// applying "Smart Inheritance": a generic/broader code (e.g. "en") that is a prefix of the
    /// model's dialect (e.g. "en-us") inherits the model's full specific dialect string.
    /// </summary>
    internal static string ResolveForcedLanguageCode(
        string forcedLanguage,
        string modelEspeakCode,
        string[] modelEspeakParts)
    {
        ReadOnlySpan<char> forced = forcedLanguage.AsSpan().Trim();

        if (forced.IsEmpty)
        {
            return modelEspeakCode;
        }

        int partIndex = 0;
        int segmentStart = 0;
        bool isGenericPrefix = true;

        for (int i = 0; i <= forced.Length; i++)
        {
            bool isEnd = i == forced.Length;
            bool isSeparator = !isEnd && forced[i] is '-' or '_';

            if (!isEnd && !isSeparator)
            {
                continue;
            }

            ReadOnlySpan<char> segment = forced[segmentStart..i];
            segmentStart = i + 1;

            // Mirrors StringSplitOptions.RemoveEmptyEntries from the previous implementation.
            if (segment.IsEmpty)
            {
                continue;
            }

            if (partIndex >= modelEspeakParts.Length ||
                !segment.Equals(modelEspeakParts[partIndex], StringComparison.OrdinalIgnoreCase))
            {
                isGenericPrefix = false;
                break;
            }

            partIndex++;
        }

        isGenericPrefix &= partIndex > 0 && partIndex <= modelEspeakParts.Length;

        // If the request is a broader version of the model's language, inherit model specifics.
        // Otherwise, respect the client's explicit dialect choice. The common inheritance path
        // returns the cached model string without allocating a normalized forced-language copy.
        return isGenericPrefix
            ? modelEspeakCode
            : forced.ToString().ToLowerInvariant();
    }

    /// <summary>
    /// Chunks text into language-detection candidates with context scoped to semantic sentences.
    /// Script changes are hard boundaries; punctuation is soft unless protected as lexical/technical syntax.
    /// 
    /// If a forced language is provided:
    /// - Bypasses the heavy Lingua statistical detector entirely to save CPU resources.
    /// - Applies "Smart Inheritance": if the requested language is a broader prefix of the loaded 
    ///   model's dialect (e.g. requesting "en" on an "en-us" model), it inherits the model's specific 
    ///   details. If a completely different dialect or language is requested, it trusts the API request directly.
    /// - Preserves full tokenization so punctuation boundaries and spacing remain intact for downstream phonemization.
    /// </summary>
    public List<TextChunk> ProcessTextToLanguageTokens(
        string text,
        string? forcedLanguage = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        if (!string.IsNullOrWhiteSpace(forcedLanguage))
            return ProcessTextToLanguageTokens(text, forcedLanguage, null);

        int end = FindSentenceEnd(text, 0, out _);
        if (end == text.Length)
            return ProcessTextToLanguageTokens(text, forcedLanguage, new SentenceAnalysis(text.AsMemory()));

        var result = new List<TextChunk>(EstimateResultCapacity(text.Length));
        int start = 0;
        bool insideQuote = false;
        while (start < text.Length)
        {
            var analysis = new SentenceAnalysis(text.AsMemory(start, end - start), insideQuote);
            string sentence = text.Substring(start, end - start);
            if (string.IsNullOrWhiteSpace(sentence))
            {
                result.Add(new TextChunk { Text = sentence, DetectedLanguage = "universal",
                    Probability = 1, IsReliable = true, IsPunctuationOrSpace = true, Script = "None" });
            }
            else
            {
                result.AddRange(ProcessTextToLanguageTokens(sentence, forcedLanguage, analysis));
                insideQuote = analysis.InsideQuote;
            }
            start = end;
            if (start < text.Length) end = FindSentenceEnd(text, start, out _);
        }
        return result;
    }

    /// <summary>Uses the shared sentence classifier without applying an audio length limit.</summary>
    internal int FindSentenceEnd(string text, int start, out bool finished) =>
        _textChunker.FindSentenceEnd(text.AsSpan(), start, out finished);

    /// <summary>Tokenizes one audio/IPA fragment while preserving its semantic sentence context.</summary>
    internal List<TextChunk> ProcessTextToLanguageTokens(
        string text,
        string? forcedLanguage,
        SentenceAnalysis? sentenceAnalysis)
    {
        string? resolvedForcedCode = string.IsNullOrWhiteSpace(forcedLanguage) ? null :
            ResolveForcedLanguageCode(forcedLanguage, _modelEspeakCode, _modelEspeakParts);
        return ProcessResolvedTextToLanguageTokens(text, resolvedForcedCode, sentenceAnalysis);
    }

    // The request session has already resolved the explicit voice, including native availability.
    internal List<TextChunk> ProcessResolvedTextToLanguageTokens(
        string text, string? resolvedForcedCode, SentenceAnalysis? sentenceAnalysis)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var result = new List<TextChunk>(EstimateResultCapacity(text.Length));

        // Debug retains the original eager diagnostic order and confidence provenance.
        if (_logger.IsEnabled(LogLevel.Debug)) GetSentenceContext(sentenceAnalysis);

        // TEXT TOKENIZATION
        // A single span scan replaces Regex.Matches() here. It preserves the original logical
        // token groups while avoiding MatchCollection, Match, and match.Value allocations.
        var currentSubPhrase = new StringBuilder(Math.Min(Math.Max(text.Length, 16), 256));
        ScriptType currentScript = ScriptType.None;
        bool hasLetters = false;
        bool hasSpeakableContent = false;
        bool insideQuote = sentenceAnalysis?.InsideQuote ?? false;
        int analysisBoundaryIndex = 0;
        List<(int Offset, string Text)>? technicalParts = null;

        // Technical parts occupy neutral spaces in the analysis phrase. Their original text is
        // retained separately for speech, so they neither vote in Lingua nor split surrounding prose.
        // Only punctuation, quote boundaries, and incompatible scripts finish an analysis phrase.
        void FlushPhrase()
        {
            if (currentSubPhrase.Length == 0)
            {
                return;
            }

            string phrase = currentSubPhrase.ToString();
            TextChunk decision;

            if (hasLetters)
            {
                // LANGUAGE ASSIGNMENT
                if (resolvedForcedCode != null)
                {
                    // FAST PATH: Language is forced. Bypass Lingua and assign the resolved code directly.
                    decision = new TextChunk
                    {
                        Text = phrase,
                        DetectedLanguage = resolvedForcedCode,
                        Probability = 1.0,
                        IsReliable = true,
                        IsPunctuationOrSpace = false,
                        Script = GetScriptName(currentScript),
                        RawTop5 = ForcedLanguageDiagnostic
                    };
                }
                else
                {
                    // AUTOMATIC PATH: Use available local evidence and model/script fallback.
                    decision = ProcessSubPhrase(
                        phrase,
                        currentScript,
                        sentenceAnalysis,
                        allowSentenceContext: !insideQuote);
                }
            }
            else if (technicalParts is { Count: > 0 })
            {
                decision = hasSpeakableContent && currentScript == ScriptType.None
                    ? ResolveNumericContext(phrase)
                    : ResolveTechnicalContext(technicalParts[0].Text, currentScript);
            }
            else if (hasSpeakableContent)
            {
                decision = ResolveNumericContext(phrase);
            }
            else
            {
                // Punctuation, spaces, and non-pronounceable symbols are universal.
                decision = new TextChunk
                {
                    Text = phrase,
                    DetectedLanguage = "universal",
                    Probability = 1.0,
                    IsReliable = true,
                    IsPunctuationOrSpace = true,
                    Script = "None"
                };
            }

            if (technicalParts is not { Count: > 0 })
            {
                result.Add(decision);
            }
            else
            {
                int start = 0;
                foreach (var part in technicalParts)
                {
                    AppendOrdinarySpeechPart(phrase.AsSpan(start, part.Offset - start), decision);
                    result.Add(decision with
                    {
                        Text = part.Text,
                        IsTechnical = true,
                        IsPunctuationOrSpace = false,
                        RawTop5 = hasLetters ? TechnicalContextDiagnostic : decision.RawTop5
                    });

                    LogTechnicalContext(part.Text, decision.DetectedLanguage);

                    start = part.Offset + 1;
                }

                AppendOrdinarySpeechPart(phrase.AsSpan(start), decision);
            }

            // Reset for the next chunk
            currentSubPhrase.Clear();
            technicalParts?.Clear();
            currentScript = ScriptType.None;
            hasLetters = false;
            hasSpeakableContent = false;
        }

        // Adds ordinary speech with its shared language decision; punctuation-only parts remain universal.
        void AppendOrdinarySpeechPart(ReadOnlySpan<char> part, TextChunk decision)
        {
            if (part.IsEmpty)
            {
                return;
            }

            AnalyzeSpeakableContent(part, out bool partHasLetters, out bool partHasDigits);
            if (partHasLetters || partHasDigits)
            {
                result.Add(decision with { Text = part.ToString(), IsTechnical = false });
                return;
            }

            result.Add(new TextChunk
            {
                Text = part.ToString(),
                DetectedLanguage = "universal",
                Probability = 1.0,
                IsReliable = true,
                IsPunctuationOrSpace = true,
                Script = "None"
            });
        }

        // Appends one already-classified script run to the current phrase.
        // Hiragana/Katakana may share a run; all other script transitions are hard boundaries.
        void AppendScriptRun(ReadOnlySpan<char> run, ScriptType runScript)
        {
            if (run.IsEmpty)
            {
                return;
            }

            if (currentScript != ScriptType.None &&
                !AreScriptsCompatible(currentScript, runScript))
            {
                FlushPhrase();
            }

            currentScript = runScript;
            hasLetters = true;
            hasSpeakableContent = true;
            currentSubPhrase.Append(run);
        }

        // Splits a word into Unicode-script runs without allocating substrings.
        // Neutral digits/combining marks stay attached to the surrounding run. This is especially
        // important for Japanese: 日本語のテスト becomes Han "日本語" + Kana "のテスト",
        // allowing Han to use Mandarin while Hiragana/Katakana use Japanese.
        void AppendWord(ReadOnlySpan<char> word)
        {
            if (word.IsEmpty)
            {
                return;
            }

            AnalyzeSpeakableContent(
                word,
                out bool fragmentHasLetters,
                out bool fragmentHasDecimalDigits);

            // Numbers and combining marks are language-neutral. Keep numeric content inside the
            // surrounding phrase, but do not let them choose or change a writing system.
            if (!fragmentHasLetters)
            {
                currentSubPhrase.Append(word);
                hasSpeakableContent |= fragmentHasDecimalDigits;
                return;
            }

            int runStart = 0;
            int scanIndex = 0;
            ScriptType runScript = ScriptType.None;

            while (scanIndex < word.Length)
            {
                int runeLength = TextBoundaries.DecodeRune(word[scanIndex..], out Rune rune);

                if (TextBoundaries.IsLetterRune(rune))
                {
                    ScriptType script = DetectScript(rune);

                    if (script != ScriptType.Other)
                    {
                        if (runScript == ScriptType.None)
                        {
                            runScript = script;
                        }
                        else if (!AreScriptsCompatible(runScript, script))
                        {
                            AppendScriptRun(word[runStart..scanIndex], runScript);
                            runStart = scanIndex;
                            runScript = script;
                        }
                    }
                }

                scanIndex += runeLength;
            }

            if (runScript == ScriptType.None)
            {
                // Unicode letters outside our known script table keep the previous generic behavior.
                AppendScriptRun(word, ScriptType.Other);
                return;
            }

            AppendScriptRun(word[runStart..], runScript);
        }

        // Retain speech boundaries while allowing ordinary words on both sides to share one vote.
        // Neutral symbols inherit the current script; real script transitions still end the phrase.
        void AppendTechnicalRun(ReadOnlySpan<char> run, ScriptType runScript)
        {
            if (run.IsEmpty)
            {
                return;
            }

            // An explicit language needs no shared analysis buffer or pending speech parts.
            if (resolvedForcedCode != null)
            {
                FlushPhrase();
                TextChunk forced = ResolveTechnicalContext(run.ToString(), runScript);
                result.Add(forced);
                LogTechnicalContext(forced.Text, forced.DetectedLanguage);
                return;
            }

            if (runScript == ScriptType.None)
            {
                AnalyzeSpeakableContent(run, out _, out bool hasDigits);
                hasSpeakableContent |= hasDigits;
            }

            if (runScript != ScriptType.None)
            {
                if (currentScript != ScriptType.None &&
                    !AreScriptsCompatible(currentScript, runScript))
                {
                    FlushPhrase();
                }

                currentScript = runScript;
            }

            technicalParts ??= new List<(int Offset, string Text)>(4);
            technicalParts.Add((currentSubPhrase.Length, run.ToString()));
            currentSubPhrase.Append(' ');
        }

        // Logs an inherited technical language decision only when debug diagnostics are enabled.
        void LogTechnicalContext(string run, string code)
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug(
                    "[LANG-DEBUG] \"{Text}\" — technical context → {Code}",
                    run,
                    code);
            }
        }

        // Numeric text contributes no language evidence. Reuse the selected pronunciation of
        // the nearest permitted neighbor, then reliable sentence context, then the model.
        TextChunk ResolveNumericContext(string run, bool isTechnical = false)
        {
            string code = _modelEspeakCode;
            double probability = 0;
            bool reliable = false;
            IReadOnlyList<string> diagnostic = ModelLanguageFallbackDiagnostic;

            if (resolvedForcedCode != null)
            {
                code = resolvedForcedCode;
                probability = 1;
                reliable = true;
                diagnostic = ForcedLanguageDiagnostic;
            }
            else if (GetPreviousSpeechContext() is { } previous && HasPronunciationLanguage(previous))
            {
                code = previous.DetectedLanguage;
                probability = previous.Probability;
                reliable = previous.IsReliable;
                diagnostic = NumericContextDiagnostic;
            }
            else if (!insideQuote && GetSentenceContext(sentenceAnalysis) is { } context &&
                context.Confidence >= _overrideThreshold)
            {
                code = context.EspeakCode;
                probability = context.Confidence;
                reliable = true;
                diagnostic = NumericContextDiagnostic;
            }

            return new TextChunk
            {
                Text = run, DetectedLanguage = code, Probability = probability, IsReliable = reliable,
                IsPunctuationOrSpace = false, Script = "None", RawTop5 = diagnostic, IsTechnical = isTechnical
            };
        }

        // A phrase containing only technical syntax has no lexical evidence for Lingua.
        // Reuse sentence/neighbor context or the existing script/model fallback in that case.
        TextChunk ResolveTechnicalContext(string run, ScriptType runScript)
        {
            // Keep numeric exceptions such as times on the same routing path as plain digits.
            if (runScript == ScriptType.None)
            {
                AnalyzeSpeakableContent(run.AsSpan(), out _, out bool hasDigits);
                if (hasDigits) return ResolveNumericContext(run, isTechnical: true);
            }

            string code;
            double probability;
            bool reliable;

            if (resolvedForcedCode != null)
            {
                code = resolvedForcedCode;
                probability = 1.0;
                reliable = true;
            }
            else
            {
                string? capabilityCode = runScript switch
                {
                    ScriptType.Han => "cmn",
                    ScriptType.Hiragana or ScriptType.Katakana => "ja",
                    _ => null
                };

                if (capabilityCode != null)
                {
                    code = capabilityCode;
                    probability = 1.0;
                    reliable = true;
                }
                else if (!insideQuote &&
                         GetSentenceContext(sentenceAnalysis) is { } context &&
                         context.Confidence >= _overrideThreshold &&
                         IsLanguageScriptCompatible(context.Language, runScript))
                {
                    code = context.EspeakCode;
                    probability = context.Confidence;
                    reliable = true;
                }
                else if (TryGetPreviousTechnicalContext(runScript, out TextChunk previous))
                {
                    code = previous.DetectedLanguage;
                    probability = previous.Probability;
                    reliable = previous.IsReliable;
                }
                else if (IsModelScriptCompatible(runScript) &&
                         (_detector != null || _modelScript is not (ScriptType.None or ScriptType.Other)))
                {
                    code = _modelEspeakCode;
                    probability = 1.0;
                    reliable = true;
                }
                else
                {
                    var (fallbackCode, _) = ResolveScriptFallback(run.AsSpan(), runScript);
                    code = fallbackCode ?? _modelEspeakCode;
                    probability = 0;
                    reliable = false;
                }
            }

            return new TextChunk
            {
                Text = run,
                DetectedLanguage = code,
                Probability = probability,
                IsReliable = reliable,
                IsPunctuationOrSpace = false,
                Script = GetScriptName(runScript),
                RawTop5 = TechnicalContextDiagnostic,
                IsTechnical = true
            };
        }

        // The most recent spoken part is a boundary even when its language is uncertain.
        // Quotes, raw phonemes and semantic sentence changes clear the saved neighbor.
        TextChunk? GetPreviousSpeechContext()
        {
            for (int i = result.Count - 1; i >= analysisBoundaryIndex; i--)
            {
                if (result[i].IsPunctuationOrSpace) continue;
                return result[i];
            }
            return sentenceAnalysis?.PreviousSpeechContext;
        }

        // Technical inheritance retains its reliable same-script requirement.
        bool TryGetPreviousTechnicalContext(ScriptType runScript, out TextChunk previous)
        {
            if (GetPreviousSpeechContext() is { } candidate &&
                CanSupplyTechnicalContext(candidate, GetScriptName(runScript)))
            {
                previous = candidate;
                return true;
            }
            previous = null!;
            return false;
        }

        // Splits technical syntax only at real script changes while keeping universal symbols with their run.
        void AppendTechnicalSpan(ReadOnlySpan<char> span)
        {
            if (span.IsEmpty)
            {
                return;
            }

            AnalyzeSpeakableContent(
                span,
                out bool fragmentHasLetters,
                out _);

            if (!fragmentHasLetters)
            {
                AppendTechnicalRun(span, ScriptType.None);
                return;
            }

            int runStart = 0;
            int scanIndex = 0;
            ScriptType runScript = ScriptType.None;

            while (scanIndex < span.Length)
            {
                int runeLength = TextBoundaries.DecodeRune(span[scanIndex..], out Rune rune);

                if (TextBoundaries.IsLetterRune(rune))
                {
                    ScriptType script = DetectScript(rune);

                    if (script != ScriptType.Other)
                    {
                        if (runScript == ScriptType.None)
                        {
                            runScript = script;
                        }
                        else if (!AreScriptsCompatible(runScript, script))
                        {
                            AppendTechnicalRun(span[runStart..scanIndex], runScript);
                            runStart = scanIndex;
                            runScript = script;
                        }
                    }
                }

                scanIndex += runeLength;
            }

            AppendTechnicalRun(
                span[runStart..],
                runScript == ScriptType.None ? ScriptType.Other : runScript);
        }

        // Quotes are hard boundaries for language analysis but silent in the phoneme stream.
        // If removing one would directly glue two word cores together, preserve exactly one
        // ordinary separator; otherwise do not invent any pause.
        void AppendSilentQuoteBoundary(ReadOnlySpan<char> fullText, int quoteIndex, int quoteLength)
        {
            FlushPhrase();

            bool needsSeparator = TextBoundaries.NeedsQuoteSeparator(fullText, quoteIndex, quoteLength);

            if (needsSeparator)
            {
                result.Add(new TextChunk
                {
                    Text = " ",
                    DetectedLanguage = "universal",
                    Probability = 1.0,
                    IsReliable = true,
                    IsPunctuationOrSpace = true,
                    Script = "None"
                });
            }

            analysisBoundaryIndex = result.Count;
            insideQuote = !insideQuote;
            if (sentenceAnalysis != null) sentenceAnalysis.PreviousSpeechContext = null;
        }

        // Punctuation is a SOFT language-boundary candidate: it ends the current detection phrase
        // but remains a universal token. Script transitions are the only unconditional language
        // boundaries; sentence context can later assign the same language on both sides.
        void AppendSoftPunctuation(ReadOnlySpan<char> punctuation)
        {
            FlushPhrase();

            result.Add(new TextChunk
            {
                Text = punctuation.ToString(),
                DetectedLanguage = "universal",
                Probability = 1.0,
                IsReliable = true,
                IsPunctuationOrSpace = true,
                Script = "None"
            });
        }

        // Fast path: most words contain no lexical hyphen and go directly through AppendWord.
        // Hyphenated words only pay the extra script-boundary checks when a lexical hyphen exists.
        void AppendWordToken(ReadOnlySpan<char> word)
        {
            if (word.IndexOfAny(_rules.LexicalHyphens) < 0)
            {
                AppendWord(word);
                return;
            }

            int fragmentStart = 0;
            int searchStart = 0;

            while (searchStart < word.Length)
            {
                int relativeIndex = word[searchStart..].IndexOfAny(_rules.LexicalHyphens);
                if (relativeIndex < 0)
                {
                    break;
                }

                int hyphenIndex = searchStart + relativeIndex;

                if (ShouldSplitAtLexicalHyphen(word, hyphenIndex))
                {
                    AppendWord(word[fragmentStart..hyphenIndex]);
                    AppendSoftPunctuation(word.Slice(hyphenIndex, 1));
                    fragmentStart = hyphenIndex + 1;
                }

                searchStart = hyphenIndex + 1;
            }

            AppendWord(word[fragmentStart..]);
        }

        ReadOnlySpan<char> input = text.AsSpan();
        int index = 0;

        while (index < input.Length)
        {
            int currentLength = TextBoundaries.DecodeRune(input[index..], out Rune currentRune);

            // Emoji are neutral source text, including presentation selectors on punctuation.
            // Preserve their full text element without creating a new language-analysis phrase.
            if (EmojiTextRecognizer.TryGetSpanLength(input[index..], _rules, out int emojiLength))
            {
                currentSubPhrase.Append(input.Slice(index, emojiLength));
                index += emojiLength;
                continue;
            }

            // PROTECTED TECHNICAL SPAN: preserve URL/email/path/query/code punctuation as one
            // structural token, but do not let code-like text cast an independent Lingua vote.
            if (TechnicalTextRecognizer.TryGetProtectedSpanLength(input, index, _rules, out int technicalLength, out var tokenKind))
            {
                ReadOnlySpan<char> token = input.Slice(index, technicalLength);
                if (tokenKind == TechnicalTextRecognizer.TokenKind.Technical)
                    AppendTechnicalSpan(token);
                else
                {
                    // Words keep their ordinary language evidence and lexical connectors;
                    // only the separating slash uses the model's character-name voice.
                    int start = 0;
                    for (int slash = token.IndexOf('/'); slash >= 0;)
                    {
                        AppendWordToken(token[start..slash]);
                        AppendTechnicalSpan(token.Slice(slash, 1));
                        start = slash + 1;
                        int next = token[start..].IndexOf('/');
                        slash = next < 0 ? -1 : start + next;
                    }
                    AppendWordToken(token[start..]);
                }
                index += technicalLength;
                continue;
            }

            // Visual quotes split language-analysis context but are not phonetic punctuation.
            if (TextBoundaries.IsVisualQuote(currentRune, _rules))
            {
                AppendSilentQuoteBoundary(input, index, currentLength);
                index += currentLength;
                continue;
            }

            // A period after a recognized abbreviation/initial belongs to the surrounding language
            // phrase instead of creating a tiny independent chunk such as "Dr" + "." + "Smith".
            if (currentRune.Value <= char.MaxValue &&
                TextBoundaries.IsPeriodLike((char)currentRune.Value, _rules) &&
                ShouldKeepAbbreviationPeriod(input, index))
            {
                currentSubPhrase.Append(input.Slice(index, currentLength));
                index += currentLength;
                continue;
            }

            // GROUP 1: punctuation/dashes are soft language-boundary candidates.
            if (TextBoundaries.IsBoundaryPunctuation(currentRune, _rules))
            {
                int start = index;
                index += currentLength;

                while (index < input.Length)
                {
                    int punctuationLength = TextBoundaries.DecodeRune(
                        input[index..],
                        out Rune punctuationRune);

                    if (EmojiTextRecognizer.TryGetSpanLength(input[index..], _rules, out _) ||
                        !TextBoundaries.IsBoundaryPunctuation(punctuationRune, _rules))
                    {
                        break;
                    }

                    index += punctuationLength;
                }

                AppendSoftPunctuation(input[start..index]);
                continue;
            }

            // GROUP 2: Words with optional internal connectors.
            if (TextBoundaries.IsWordCoreRune(currentRune))
            {
                int start = index;
                index += currentLength;

                while (index < input.Length)
                {
                    int nextLength = TextBoundaries.DecodeRune(
                        input[index..],
                        out Rune nextRune);

                    if (TextBoundaries.IsWordCoreRune(nextRune))
                    {
                        index += nextLength;
                        continue;
                    }

                    if (nextRune.Value <= char.MaxValue &&
                        TextBoundaries.IsWordConnector((char)nextRune.Value, _rules))
                    {
                        int afterConnector = index + nextLength;

                        if (afterConnector < input.Length)
                        {
                            int followingLength = TextBoundaries.DecodeRune(
                                input[afterConnector..],
                                out Rune followingRune);

                            if (TextBoundaries.IsWordCoreRune(followingRune))
                            {
                                index = afterConnector + followingLength;
                                continue;
                            }
                        }
                    }

                    break;
                }

                AppendWordToken(input[start..index]);
                continue;
            }

            // GROUP 3: Spaces and unrecognized symbols. They stay attached to the current
            // phrase exactly like the previous fallback group, preserving text layout.
            int garbageStart = index;
            index += currentLength;

            while (index < input.Length)
            {
                int nextLength = TextBoundaries.DecodeRune(
                    input[index..],
                    out Rune nextRune);

                bool isBoundaryPunctuation = TextBoundaries.IsBoundaryPunctuation(nextRune, _rules);

                if (isBoundaryPunctuation || TextBoundaries.IsVisualQuote(nextRune, _rules) || TextBoundaries.IsWordCoreRune(nextRune) ||
                    TechnicalTextRecognizer.TryGetSpanLength(input, index, _rules, out _))
                {
                    break;
                }

                index += nextLength;
            }

            currentSubPhrase.Append(input[garbageStart..index]);
        }

        // Flush anything left at the end of the text. Punctuation intentionally remains as
        // separate universal tokens; voice caching downstream removes redundant SetVoice calls
        // without sacrificing pauses or sentence-level prosody.
        FlushPhrase();
        if (sentenceAnalysis != null)
        {
            sentenceAnalysis.InsideQuote = insideQuote;
            for (int i = result.Count - 1; i >= analysisBoundaryIndex; i--)
            {
                if (result[i].IsPunctuationOrSpace) continue;
                sentenceAnalysis.PreviousSpeechContext = result[i];
                break;
            }
        }
        return result;
    }

    /// <summary>Requires a reliable same-script neighbor without crossing raw phoneme boundaries.</summary>
    private static bool CanSupplyTechnicalContext(TextChunk candidate, string script) =>
        candidate.IsReliable && candidate.Script == script && HasPronunciationLanguage(candidate);

    /// <summary>Accepts an existing pronunciation choice without promoting its confidence.</summary>
    private static bool HasPronunciationLanguage(TextChunk candidate) =>
        !candidate.IsRawPhonemes &&
        !candidate.DetectedLanguage.Equals("universal", StringComparison.OrdinalIgnoreCase) &&
        !candidate.DetectedLanguage.Equals("raw", StringComparison.OrdinalIgnoreCase);

    // Keep raw phonemes and code/URL/file identifiers neutral in sentence context.
    // Whole-source text is reused; a buffer is created only for the first protected span.
    private string GetSentenceAnalysisText(ReadOnlyMemory<char> source)
    {
        ReadOnlySpan<char> text = source.Span;
        StringBuilder? analysis = null;
        int start = 0;
        int index = 0;
        while (index < text.Length)
        {
            int length;
            if (PhonemeBlockRecognizer.TryGetAt(text, index, out var block)) length = block.Length;
            else if (!TechnicalTextRecognizer.TryGetSpanLength(text, index, _rules, out length))
            {
                index += TextBoundaries.DecodeRune(text[index..], out _);
                continue;
            }

            analysis ??= new StringBuilder(Math.Min(text.Length, 256));
            analysis.Append(text.Slice(start, index - start));
            analysis.Append(' ');
            index += length;
            start = index;
        }

        if (analysis == null)
        {
            return source.ToString();
        }

        analysis.Append(text[start..]);
        return analysis.ToString();
    }

    // Computes the original sentence verdict once, without retaining text across requests.
    private SentenceLanguageContext? GetSentenceContext(SentenceAnalysis? state)
    {
        if (state == null) return null;
        if (state.PendingText is not { } text)
            return state.Context.Language == Language.Unknown ? null : state.Context;

        state.PendingText = null;
        if (_detector == null) return null;

        string analysis = GetSentenceAnalysisText(text);
        if (CountLetters(analysis.AsSpan()) < _minSentenceLength) return null;

        var confidences = _detector.ComputeLanguageConfidenceValues(analysis);
        Language bestLanguage = Language.Unknown;
        double bestConfidence = -1;
        foreach (var confidence in confidences)
        {
            if (confidence.Value <= bestConfidence) continue;

            bestLanguage = confidence.Key;
            bestConfidence = confidence.Value;
        }

        if (bestLanguage == Language.Unknown || !(bestConfidence >= 0)) return null;

        state.Context = new SentenceLanguageContext(
            bestLanguage,
            _mapper.MapBackToEspeak(bestLanguage, _modelEspeakCode),
            bestConfidence);

        if (_logger.IsEnabled(LogLevel.Debug) && bestConfidence < _overrideThreshold)
        {
            _logger.LogDebug(
                "[LANG-DEBUG] Sentence context → {Code} | conf={Conf:0.0000} < threshold={Threshold:0.0000}; using chunk detection",
                state.Context.EspeakCode,
                bestConfidence,
                _overrideThreshold);
        }
        else if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug("[LANG-DEBUG] Sentence context → {Code} | conf={Conf:0.0000}; available for ambiguous chunks",
                state.Context.EspeakCode, bestConfidence);
        }

        return state.Context;
    }

    /// <summary>
    /// Analyzes a chunk of text with local detector evidence first. Sentence context and the
    /// loaded-model bias are used only to stabilize short fragments whose local verdict is ambiguous.
    /// </summary>
    private TextChunk ProcessSubPhrase(
        string text,
        ScriptType script,
        SentenceAnalysis? sentenceAnalysis,
        bool allowSentenceContext)
    {
        string cleanText = text.Trim();
        int letterCount = CountLetters(cleanText.AsSpan());

        // SCRIPT CAPABILITY ROUTING:
        // eSpeak can pronounce Han through Mandarin, but its Japanese frontend does not resolve
        // Kanji readings without an external dictionary. Keep the engine dependency-free by routing
        // Han to Mandarin and reserving Japanese for Hiragana/Katakana. This applies only to automatic
        // detection; an API-forced language is handled earlier in FlushPhrase and remains authoritative.
        string? capabilityCode = script switch
        {
            ScriptType.Han => "cmn",
            ScriptType.Hiragana or ScriptType.Katakana => "ja",
            _ => null
        };

        if (capabilityCode != null)
        {
            var capabilityChunk = new TextChunk
            {
                Text = text,
                DetectedLanguage = capabilityCode,
                Probability = 1.0,
                IsReliable = true,
                IsPunctuationOrSpace = false,
                Script = GetScriptName(script),
                RawTop5 = ScriptCapabilityRouteDiagnostic
            };

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug(
                    "[LANG-DEBUG] \"{Text}\" — script capability route → {Code}",
                    text,
                    capabilityCode);
            }

            return capabilityChunk;
        }

        bool canFavorModelLanguage = IsModelScriptCompatible(script);
        bool debugEnabled = _logger.IsEnabled(LogLevel.Debug);

        if (_detector == null)
        {
            // An unmapped model language has no known script; it must not absorb every known script.
            bool useModelLanguage = _modelScript is not (ScriptType.None or ScriptType.Other) &&
                canFavorModelLanguage;
            var (code, diagnostic) = useModelLanguage
                ? (_modelEspeakCode, ModelLanguageFallbackDiagnostic)
                : ResolveScriptFallback(cleanText.AsSpan(), script);

            return CreateFallbackChunk(text, script, code ?? _modelEspeakCode,
                code == null ? ModelLanguageFallbackDiagnostic : diagnostic);
        }

        // LOCAL DETECTOR FIRST:
        // Always inspect the actual chunk before applying sentence/model context. Keeping the
        // runner-up matters: 0.53 / 0.44 is qualitatively different from a near tie such as
        // 0.51 / 0.49 even though both winners are above 0.5.
        var confidences = _detector.ComputeLanguageConfidenceValues(cleanText);

        IReadOnlyList<string> rawTop5 = debugEnabled
            ? BuildTopDiagnostics(confidences)
            : Array.Empty<string>();

        Language rawBestLanguage = Language.Unknown;
        double rawBestProbability = -1;
        double rawSecondProbability = -1;
        double rawModelProbability = 0;

        foreach (var kvp in confidences)
        {
            double probability = kvp.Value;

            if (_modelLinguaLang.HasValue && kvp.Key == _modelLinguaLang.Value)
            {
                rawModelProbability = probability;
            }

            if (probability > rawBestProbability)
            {
                rawSecondProbability = rawBestProbability;
                rawBestProbability = probability;
                rawBestLanguage = kvp.Key;
            }
            else if (probability > rawSecondProbability)
            {
                rawSecondProbability = probability;
            }
        }

        // Compute the existing native-language prior before accepting a short foreign winner.
        // This does not replace confidence/margin; it only prevents tiny fragments from bypassing
        // the configured short-text bonus before that bonus gets a chance to participate.
        double currentMultiplier = 1.0;

        if (canFavorModelLanguage)
        {
            if (letterCount <= _minLimit)
            {
                currentMultiplier = 1.0 + _maxBonus;
            }
            else if (letterCount < _maxLimit)
            {
                double ratio = (double)(_maxLimit - letterCount) / (_maxLimit - _minLimit);
                currentMultiplier = 1.0 + (_maxBonus * ratio);
            }
        }

        double rawMargin = rawBestProbability - Math.Max(0.0, rawSecondProbability);

        bool requiresForeignValidation =
            canFavorModelLanguage &&
            _foreignValidationMaxLetters > 0 &&
            letterCount <= _foreignValidationMaxLetters &&
            _modelLinguaLang.HasValue &&
            rawBestLanguage != Language.Unknown &&
            rawBestLanguage != _modelLinguaLang.Value;

        bool survivesModelPrior =
            !requiresForeignValidation ||
            rawBestProbability > rawModelProbability * currentMultiplier;

        bool hasConvincingLocalWinner =
            rawBestLanguage != Language.Unknown &&
            rawBestProbability >= _localWinnerProbabilityFloor &&
            rawMargin >= _localWinnerMarginFloor &&
            survivesModelPrior;

        // A convincing local verdict is authoritative. Sentence context and the loaded model
        // are not allowed to swallow a real short code-switch such as "pero" or "d'accord".
        // Very short foreign winners must additionally survive the configured native-language prior.
        if (hasConvincingLocalWinner)
        {
            string localCode = _mapper.MapBackToEspeak(rawBestLanguage, _modelEspeakCode);

            var localChunk = new TextChunk
            {
                Text = text,
                DetectedLanguage = localCode,
                Probability = rawBestProbability,
                IsReliable = true,
                IsPunctuationOrSpace = false,
                Script = GetScriptName(script),
                RawTop5 = rawTop5
            };

            if (debugEnabled)
            {
                _logger.LogDebug(
                    "[LANG-DEBUG] \"{Text}\" ({LetterCount} letters) → {Code} [LOCAL DETECTOR, conf={Conf:0.0000}, margin={Margin:0.0000}] | raw: {Raw}",
                    text,
                    letterCount,
                    localCode,
                    rawBestProbability,
                    rawMargin,
                    string.Join(", ", rawTop5));
            }

            return localChunk;
        }

        // SENTENCE-CONTEXT OVERRIDE:
        // Short-fragment inheritance still works, but only after local evidence has been inspected
        // and found ambiguous. This keeps the original stabilization behaviour without suppressing
        // a convincing foreign insert in an otherwise dominant sentence.
        if (allowSentenceContext &&
            letterCount < _maxLimit &&
            GetSentenceContext(sentenceAnalysis) is { } context &&
            context.Confidence >= _overrideThreshold &&
            IsLanguageScriptCompatible(context.Language, script))
        {
            var contextChunk = new TextChunk
            {
                Text = text,
                DetectedLanguage = context.EspeakCode,
                Probability = context.Confidence,
                IsReliable = true,
                IsPunctuationOrSpace = false,
                Script = GetScriptName(script),
                RawTop5 = rawTop5
            };

            if (debugEnabled)
            {
                _logger.LogDebug(
                    "[LANG-DEBUG] \"{Text}\" ({LetterCount} letters) → {Code} [SENTENCE OVERRIDE after local, conf={Conf:0.0000}, local={LocalConf:0.0000}, margin={Margin:0.0000}] | raw: {Raw}",
                    text,
                    letterCount,
                    context.EspeakCode,
                    context.Confidence,
                    Math.Max(0.0, rawBestProbability),
                    Math.Max(0.0, rawMargin),
                    string.Join(", ", rawTop5));
            }

            return contextChunk;
        }

        // DYNAMIC MODEL-LANGUAGE BONUS:
        // Only ambiguous local results reach this point. Reuse the multiplier already calculated
        // above so short foreign validation and final scoring share exactly the same prior.
        Language bestLinguaLang = Language.Unknown;
        double bestAdjustedScore = -1;
        double originalProbabilityOfBest = 0;

        foreach (var kvp in confidences)
        {
            Language lang = kvp.Key;
            double score = kvp.Value;

            if (canFavorModelLanguage &&
                _modelLinguaLang.HasValue &&
                lang == _modelLinguaLang.Value)
            {
                score *= currentMultiplier;
            }

            if (score > bestAdjustedScore)
            {
                bestAdjustedScore = score;
                bestLinguaLang = lang;
                originalProbabilityOfBest = kvp.Value;
            }
        }

        // EMERGENCY FALLBACK: every candidate scored zero, so the adjusted winner is arbitrary.
        // Try a strong script-language hint first, then the coarse script default.
        if (bestAdjustedScore <= 0)
        {
            var (fallbackCode, diagnostic) = ResolveScriptFallback(cleanText.AsSpan(), script);

            if (fallbackCode != null)
            {
                return CreateFallbackChunk(text, script, fallbackCode, diagnostic);
            }
        }

        string finalEspeakCode = _modelEspeakCode;
        if (bestLinguaLang != Language.Unknown)
        {
            finalEspeakCode = _mapper.MapBackToEspeak(bestLinguaLang, _modelEspeakCode);
        }

        var finalChunk = new TextChunk
        {
            Text = text,
            DetectedLanguage = finalEspeakCode,
            Probability = originalProbabilityOfBest,
            IsReliable = originalProbabilityOfBest > _reliabilityProbabilityThreshold,
            IsPunctuationOrSpace = false,
            Script = GetScriptName(script),
            RawTop5 = rawTop5
        };

        if (debugEnabled)
        {
            _logger.LogDebug(
                "[LANG-DEBUG] \"{Text}\" ({LetterCount} letters, x{Multiplier:0.000}) → {Code} [AMBIGUOUS LOCAL] | raw: {Raw}",
                text,
                letterCount,
                currentMultiplier,
                finalEspeakCode,
                string.Join(", ", rawTop5));
        }

        return finalChunk;
    }

    /// <summary>Chooses a language from distinctive script letters or the script's default fallback.</summary>
    private static (string? Code, IReadOnlyList<string> Diagnostic) ResolveScriptFallback(
        ReadOnlySpan<char> text,
        ScriptType script)
    {
        if (ScriptLanguageCatalog.GetHintLanguage(text, script) is { } code)
        {
            return (code, StrongLanguageHintDiagnostic);
        }

        return (ScriptLanguageCatalog.GetFallbackLanguage(script), ScriptFallbackDiagnostic);
    }

    /// <summary>Creates a script-routed chunk with diagnostic provenance and no statistical confidence.</summary>
    private TextChunk CreateFallbackChunk(
        string text,
        ScriptType script,
        string code,
        IReadOnlyList<string> diagnostic)
    {
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug("[LANG-DEBUG] \"{Text}\" — {Fallback} → {Code}",
                text, diagnostic[0], code);
        }

        return new TextChunk
        {
            Text = text,
            DetectedLanguage = code,
            Probability = 0,
            IsReliable = false,
            IsPunctuationOrSpace = false,
            Script = GetScriptName(script),
            RawTop5 = diagnostic
        };
    }

}
