global using Microsoft.Extensions.Logging;

using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;
using ONNX_Runner.Services.Text.Phonemization.Adaptation;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Models.Text;
using ONNX_Runner.Services;

// Measure synchronous managed allocations after initialization and JIT warmup.
// Delegates, input fixtures, catalogs, and models are constructed outside measured loops.
int iterations = 5_000;
foreach (string argument in args)
{
    if (!argument.StartsWith("--iterations=", StringComparison.OrdinalIgnoreCase) ||
        !int.TryParse(argument.AsSpan("--iterations=".Length), out iterations) || iterations < 1)
    {
        Console.Error.WriteLine("Usage: --iterations=<positive integer>");
        return 2;
    }
}

var chunker = new TextChunker(new ChunkerSettings { MaxChunkLength = 200 });
var boundedChunker = new TextChunker(new ChunkerSettings { MaxChunkLength = 64 });
var detector = new MixedLanguagePhonemizer(new PhonemizerSettings { SupportedLanguages = ["en", "uk"] },
    "en-us", NullLogger<MixedLanguagePhonemizer>.Instance, chunker);
var scriptOnly = new MixedLanguagePhonemizer(new PhonemizerSettings { SupportedLanguages = [] },
    "en-us", NullLogger<MixedLanguagePhonemizer>.Instance, chunker);
var mapper = new DynamicPunctuationMapper(new PiperConfig
{
    PhonemeIdMap = new Dictionary<string, int[]>
    {
        ["."] = [1],
        ["?"] = [2],
        ["!"] = [3],
        [","] = [4],
        [" "] = [5]
    }
});

const string plain = "This is a complete sentence.";
const string abbreviations = "Dr. Morgan met Prof. Lee at St. Peter Hospital.";
const string nameBinding = "id. Kovács spoke.";
const string decomposedAbbreviation = "s\u0301w. Jan arrived.";
const string supplementaryTitle = "Dr. \U00010400 Smith arrived.";
const string directionalSentence = "\u202BReady!\u202C";
const string reference = "Read Fig. 2 at 3.14, then continue. Next sentence.";
const string technical = "Please open config.prod.json before the next build.";
const string technicalSequence = "The variable user_name contains build_output.";
const string slashWords = "Nord-Norge/S\u00F8r-Norge/Vest-Norge";
const string rejectedOpener = "input/output /\u026A/";
const string nestedExplicit = "/word [[kat]]/";
const string rewritten = "Hello๚ Next… word\"word.";
string unicode = string.Concat(Enumerable.Repeat("a\u0301", 96)) + "。";
string largeEmojiToken = new string('x', 300) + "\u2764\uFE0F.json";
string longSlashWords = string.Join('/', Enumerable.Repeat("c\u0153ur", 64));
string longPhonemeBlock = "[" + string.Join(" ", Enumerable.Repeat("həˈloʊ", 50)) + "]";
string[] modelParts = ["en", "us"];
var inventoryConfig = new PiperConfig
{
    PhonemeIdMap = new Dictionary<string, int[]>
    {
        ["_"] = [0], ["^"] = [1], ["$"] = [2], [" "] = [3],
        ["a"] = [20, 21], ["ɪ"] = [22], ["aɪ"] = [30, 31], ["e"] = [40], ["\u0303"] = [41]
    }
};
var inventory = new PhonemeInventory(inventoryConfig.PhonemeIdMap);
var tensorMapper = new PiperPhonemizer(inventoryConfig, NullLogger<PiperPhonemizer>.Instance);
var modelChunker = new TextChunker(new ChunkerSettings { MaxChunkLength = 64 }, phonemeIdMap: inventoryConfig.PhonemeIdMap);
string largeTensorInput = new('a', 1024);
var adaptationConfig = new PiperConfig
{
    PhonemeIdMap = new() { ["_"] = [0], ["^"] = [1], ["$"] = [2], [" "] = [3],
        ["t"] = [10], ["s"] = [11], ["k"] = [12], ["j"] = [13], ["w"] = [14], ["h"] = [15] }
};
var adapter = new PhonemeAdapter("missing-allocation-test.csv", adaptationConfig);
var adaptedTensorMapper = new PiperPhonemizer(adaptationConfig, NullLogger<PiperPhonemizer>.Instance);
var adaptedSequence = adapter.Adapt("ʦ");
var nativeSequence = new PhonemeSequence("a");
string manyAdaptations = new('ʦ', 24);
string unlistedAdaptations = string.Concat(Enumerable.Repeat("kʲʷʰ", 24));
var preparedChunker = new TextChunker(new ChunkerSettings { MaxChunkLength = 64 },
    phonemeIdMap: adaptationConfig.PhonemeIdMap, phonemeAdapter: adapter);

var scenarios = new (string Name, Func<int> Run, long? ByteBudget)[]
{
    ("emoji/ordinary-scan", () => EmojiTextRecognizer.FindNext(plain.AsSpan(), TextChunkerRules.Default, out _), 0),
    ("emoji/composed", () => EmojiTextRecognizer.TryGetSpanLength("\U0001F469\U0001F3FD\u200D\U0001F4BB".AsSpan(), TextChunkerRules.Default, out int n) ? n : 0, 0),
    ("emoji/keycap", () => EmojiTextRecognizer.TryGetSpanLength("1\uFE0F\u20E3".AsSpan(), TextChunkerRules.Default, out int n) ? n : 0, 0),
    ("emoji/text-symbol", () => EmojiTextRecognizer.TryGetSpanLength("\u00A9".AsSpan(), TextChunkerRules.Default, out _) ? 1 : 0, 0),
    ("emoji/default-white-square", () => EmojiTextRecognizer.TryGetSpanLength("\u25FD".AsSpan(), TextChunkerRules.Default, out int n) ? n : 0, 0),
    ("emoji/default-black-square", () => EmojiTextRecognizer.TryGetSpanLength("\u25FE".AsSpan(), TextChunkerRules.Default, out int n) ? n : 0, 0),
    ("technical/classification", () => TechnicalTextRecognizer.TryGetSpanLength("user_name".AsSpan(), 0, TextChunkerRules.Default, out int n) ? n : 0, 0),
    ("technical/ordinary", () => TechnicalTextRecognizer.TryGetSpanLength("well-known".AsSpan(), 0, TextChunkerRules.Default, out int n) ? n : 0, 0),
    ("technical/slash-words", () => TechnicalTextRecognizer.TryGetProtectedSpanLength("High-fantasy/sci-fi".AsSpan(), 0, TextChunkerRules.Default, out int n, out _) ? n : 0, 0),
    ("technical/lexical-suffix", () => TechnicalTextRecognizer.TryGetSpanLength("veso-r".AsSpan(), 0, TextChunkerRules.Default, out int n) ? n : 0, 0),
    ("technical/numeric-inflection", () => TechnicalTextRecognizer.TryGetSpanLength("1-\u0439".AsSpan(), 0, TextChunkerRules.Default, out int n) ? n : 0, 0),
    ("technical/uncased-suffix", () => TechnicalTextRecognizer.TryGetSpanLength("\u6F22-\u5B57".AsSpan(), 0, TextChunkerRules.Default, out int n) ? n : 0, 0),
    ("technical/supplementary-suffix", () => TechnicalTextRecognizer.TryGetSpanLength("model-\U00010428".AsSpan(), 0, TextChunkerRules.Default, out int n) ? n : 0, 0),
    ("technical/emoji-neutral", () => TechnicalTextRecognizer.TryGetSpanLength("is\u2764\uFE0Four".AsSpan(), 0, TextChunkerRules.Default, out int n) ? n : 0, 0),
    ("technical/emoji-with-syntax", () => TechnicalTextRecognizer.TryGetSpanLength("user_\u2764\uFE0Fname".AsSpan(), 0, TextChunkerRules.Default, out int n) ? n : 0, 0),
    ("technical/emoji-keycap", () => TechnicalTextRecognizer.TryGetSpanLength("is1\uFE0F\u20E3our".AsSpan(), 0, TextChunkerRules.Default, out int n) ? n : 0, 0),
    ("technical/emoji-large", () => TechnicalTextRecognizer.TryGetSpanLength(largeEmojiToken.AsSpan(), 0, TextChunkerRules.Default, out int n) ? n : 0, 0),
    ("technical/number-exception", () => TechnicalTextRecognizer.ShouldSpeak("v1.0.9".AsSpan(), TextChunkerRules.Default) ? 1 : 0, 0),
    ("boundary/abbreviation", () => chunker.IsIntraSentencePeriod(abbreviations.AsSpan(), 2) ? 1 : 0, 0),
    ("boundary/emoji-exclamation", () => chunker.FindSentenceEnd("Alpha\u203C\uFE0F Beta.".AsSpan(), 0, out _), 0),
    ("boundary/emoji-question", () => chunker.FindSentenceEnd("Alpha\u2049\uFE0F Beta.".AsSpan(), 0, out _), 0),
    ("boundary/name-binding", () => chunker.IsIntraSentencePeriod(nameBinding.AsSpan(), 2) ? 1 : 0, 0),
    ("boundary/decomposed-abbreviation", () => chunker.IsIntraSentencePeriod(decomposedAbbreviation.AsSpan(), 3) ? 1 : 0, 0),
    ("boundary/supplementary-title", () => chunker.IsIntraSentencePeriod(supplementaryTitle.AsSpan(), 2) ? 1 : 0, 0),
    ("phoneme/single-bracket", () => SingleBracketPhonemeRecognizer.TryGetSpanLength("[t\u0361s]".AsSpan(), 0, out int n) ? n : 0, 0),
    ("phoneme/canonical-single-bracket", () => SingleBracketPhonemeRecognizer.TryGetSpanLength("[ḛ]".AsSpan(), 0, out int n) ? n : 0, 0),
    ("phoneme/ordinary-bracket", () => SingleBracketPhonemeRecognizer.TryGetSpanLength("[use ə here]".AsSpan(), 0, out int n) ? n : 0, 0),
    ("phoneme/technical-bracket", () => SingleBracketPhonemeRecognizer.TryGetSpanLength("array[ɪ]".AsSpan(), 5, out int n) ? n : 0, 0),
    ("phoneme/explicit-block", () => PhonemeBlockRecognizer.TryGetAt("[[kat]]".AsSpan(), 0, out var block) ? block.Length : 0, 0),
    ("phoneme/slash-block", () => PhonemeBlockRecognizer.TryGetAt("/həˈloʊ/".AsSpan(), 0, out var block) ? block.Length : 0, 0),
    ("phoneme/slash-single", () => PhonemeBlockRecognizer.TryGetAt("/\u0259/".AsSpan(), 0, out var block) ? block.Length : 0, 0),
    ("phoneme/slash-tie", () => PhonemeBlockRecognizer.TryGetAt("/t\u0361s/".AsSpan(), 0, out var block) ? block.Length : 0, 0),
    ("phoneme/slash-shared-letter", () => PhonemeBlockRecognizer.TryGetAt("/c\u0153ur/".AsSpan(), 0, out var block) ? block.Length : 0, 0),
    ("phoneme/slash-word-list", () => PhonemeBlockRecognizer.TryFindNext(slashWords.AsSpan(), 0, slashWords.Length, out var block) ? block.Length : 0, 0),
    ("phoneme/long-slash-word-list", () => PhonemeBlockRecognizer.TryFindNext(longSlashWords.AsSpan(), 0, longSlashWords.Length, out var block) ? block.Length : 0, 0),
    ("phoneme/rejected-opener", () => PhonemeBlockRecognizer.TryFindNext(rejectedOpener.AsSpan(), 0, rejectedOpener.Length, out var block) ? block.Length : 0, 0),
    ("phoneme/nested-explicit", () => PhonemeBlockRecognizer.TryFindNext(nestedExplicit.AsSpan(), 0, nestedExplicit.Length, out var block) ? block.Length : 0, 0),
    ("phoneme/ordinary-url", () => PhonemeBlockRecognizer.TryFindNext("https://example.test/a/b".AsSpan(), 0, 24, out var block) ? block.Length : 0, 0),
    ("phoneme/inventory-match", () => inventory.TryMatch("aɪe\u0303".AsSpan(), out int n, out _) ? n : 0, 0),
    ("phoneme/inventory-encode", () => inventory.CanEncode("aɪe\u0303aɪ".AsSpan()) ? 1 : 0, 0),
    ("phoneme/native-language-label", () => PhonemeLanguageLabels.TryFind("(123)(fr-ca) text".AsSpan(), 0, out _, out int n) ? n : 0, 0),
    // Only the returned long[6] is allocated: 24 bytes of array header plus 48 bytes of IDs.
    ("phoneme/complete-tensor", () => tensorMapper.PhonemesToIds("a", true, false).Length, 72),
    ("phoneme/native-typed-tensor", () => tensorMapper.PhonemesToIds(nativeSequence, true, false).Length, 72),
    ("phoneme/prepared-lookup", () => adapter.TryGetPlan("ʦ".AsSpan(), out _) ? 1 : 0, 0),
    ("phoneme/prepared-unit", () => adapter.ReadLength("kʲʷʰa".AsSpan()), 0),
    // One long[6] holds the joined components, the outer padding and the sentence controls.
    ("phoneme/prepared-tensor", () => adaptedTensorMapper.PhonemesToIds(adaptedSequence, true, false).Length, 72),
    // Only output text and compact retained group metadata survive; temporary arrays are pooled.
    ("phoneme/adapt-single-group", () => adapter.Adapt("ʦ").Text.Length, 240),
    ("phoneme/adapt-many-groups", () => adapter.Adapt(manyAdaptations).Text.Length, 800),
    ("phoneme/adapt-unlisted-groups", () => adapter.Adapt(unlistedAdaptations).Text.Length, 1800),
    // The shared pool is warmed before measurement; only the returned long[3075] remains allocated.
    ("phoneme/pooled-tensor", () => tensorMapper.PhonemesToIds(largeTensorInput, true, false).Length, 24_624),
    ("boundary/lowercase-letter", () => chunker.IsIntraSentencePeriod("Letter z. Continue.".AsSpan(), 8) ? 1 : 0, 0),
    ("language/inherited-code", () => MixedLanguagePhonemizer.ResolveForcedLanguageCode("en", "en-us", modelParts).Length, 0),
    ("language/strong-script-hint", () => ScriptLanguageCatalog.GetHintLanguage("Јас ќе дојдам утре.".AsSpan(), MixedLanguagePhonemizer.ScriptType.Cyrillic)?.Length ?? 0, 0),
    ("language/shared-script-hint", () => ScriptLanguageCatalog.GetHintLanguage("Јован Љиљана".AsSpan(), MixedLanguagePhonemizer.ScriptType.Cyrillic)?.Length ?? 0, 0),
    ("language/missing-script-hint", () => ScriptLanguageCatalog.GetHintLanguage("Слова".AsSpan(), MixedLanguagePhonemizer.ScriptType.Cyrillic)?.Length ?? 0, 0),
    ("punctuation/unchanged", () => mapper.Normalize(plain).Length, 0),
    ("punctuation/rewrite", () => mapper.Normalize(rewritten).Length, null),
    // The result list and its one-element array are necessary output allocations.
    // A 96-byte budget on .NET 10 permits those, but rejects copying either fixture string
    // or reserving the default four-element array. It is not a zero-output-allocation claim.
    ("chunker/single", () => chunker.Split(plain).Count, 96),
    ("chunker/abbreviations", () => chunker.Split(abbreviations).Count, 96),
    ("chunker/decomposed-abbreviation", () => chunker.Split(decomposedAbbreviation).Count, 96),
    ("chunker/supplementary-title", () => chunker.Split(supplementaryTitle).Count, 96),
    ("chunker/directional-suffix", () => chunker.Split(directionalSentence).Count, 96),
    ("chunker/single-bracket-ipa", () => chunker.Split("Say [həˈloʊ] now.").Count, 96),
    ("chunker/short-explicit-ipa", () => chunker.Split("Say [[həˈloʊ]] now.").Count, 96),
    ("chunker/model-short-ipa", () => modelChunker.Split("Say [[aɪe\u0303]] now.").Count, 96),
    ("chunker/prepared-short-ipa", () => preparedChunker.Split("Say [[kʲʷʰ]] now.").Count, 96),
    ("chunker/model-long-ipa", () => modelChunker.Split(longPhonemeBlock).Count, null),
    ("chunker/long-ipa", () => boundedChunker.Split(longPhonemeBlock).Count, null),
    ("chunker/early", () => chunker.Split(reference, earlySplit: true).Count, null),
    ("chunker/unicode-emergency", () => boundedChunker.Split(unicode).Count, null),
    ("tokenizer/forced-single", () => detector.ProcessTextToLanguageTokens(plain, "en").Count, null),
    ("tokenizer/forced-technical", () => detector.ProcessTextToLanguageTokens(technical, "en").Count, null),
    ("tokenizer/forced-technical-sequence", () => detector.ProcessTextToLanguageTokens(technicalSequence, "en").Count, null),
    // One confident local verdict must not pay for a second whole-sentence detector pass.
    ("tokenizer/automatic-single", () => detector.ProcessTextToLanguageTokens(plain).Count, 40_000),
    ("tokenizer/automatic-technical-sequence", () => detector.ProcessTextToLanguageTokens(technicalSequence).Count, null),
    ("tokenizer/script-only-single", () => scriptOnly.ProcessTextToLanguageTokens(plain).Count, null),
    ("tokenizer/script-only-technical-sequence", () => scriptOnly.ProcessTextToLanguageTokens(technicalSequence).Count, null)
};

Console.WriteLine($"Runtime: {RuntimeInformation.FrameworkDescription}; {RuntimeInformation.ProcessArchitecture}; {RuntimeInformation.OSDescription}");
Console.WriteLine($"Configuration: {BuildConfiguration()}; iterations: {iterations}; warmup: 2048 per scenario");
Console.WriteLine("Scenario\tB/op\tns/op\tAllocation budget");
long checksum = 0;
int failures = 0;
foreach (var (Name, Run, ByteBudget) in scenarios)
{
    for (int index = 0; index < 2048; index++) checksum += Run();

    long before = GC.GetAllocatedBytesForCurrentThread();
    long start = Stopwatch.GetTimestamp();
    for (int index = 0; index < iterations; index++) checksum += Run();
    long elapsed = Stopwatch.GetTimestamp() - start;
    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

    bool passed = !ByteBudget.HasValue || allocated <= ByteBudget.Value * iterations;
    if (!passed) failures++;
    string budget = ByteBudget.HasValue ? $"{(passed ? "PASS" : "FAIL")} <= {ByteBudget.Value} B/op" : "reported";
    Console.WriteLine($"{Name}\t{(double)allocated / iterations:0.##}\t{(double)elapsed / Stopwatch.Frequency * 1_000_000_000 / iterations:0.##}\t{budget}");
}

GC.KeepAlive(checksum);
int contracts = scenarios.Count(s => s.ByteBudget.HasValue);
Console.WriteLine($"Result: {contracts - failures}/{contracts} allocation budgets passed; checksum: {checksum}");
return failures == 0 ? 0 : 1;

// Labels the build mode so allocation results are not mistaken for Release measurements in Debug.
static string BuildConfiguration()
{
#if DEBUG
    return "Debug (use Release for comparisons)";
#else
    return "Release";
#endif
}
