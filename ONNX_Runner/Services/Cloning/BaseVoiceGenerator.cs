using ONNX_Runner.Services.Inference;
using ONNX_Runner.Services.Text.Phonemization;
using ONNX_Runner.Services.Audio;
using System.Buffers;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;

namespace ONNX_Runner.Services.Cloning;

/// <summary>
/// Automatically generates a baseline voice fingerprint for the currently loaded Piper TTS model.
/// OpenVoice uses this source-speaker tone embedding as the neutral point from which it shifts
/// the Piper voice toward a target cloned voice.
/// </summary>
public class BaseVoiceGenerator(
    UnifiedPhonemizer phonemizer,
    PiperRunner piperRunner,
    AudioProcessor audioProcessor,
    OpenVoiceRunner openVoice,
    PiperConfig piperConfig,
    ClonerSettings clonerConfig)
{
    private readonly UnifiedPhonemizer _phonemizer = phonemizer;
    private readonly PiperRunner _piperRunner = piperRunner;
    private readonly AudioProcessor _audioProcessor = audioProcessor;
    private readonly OpenVoiceRunner _openVoice = openVoice;
    private readonly PiperConfig _piperConfig = piperConfig;
    private readonly ClonerSettings _clonerConfig = clonerConfig;

    // OpenVoice does not publish a hard minimum duration; it only warns against references
    // that are too short. This is a Tsubaki diagnostic threshold, not an OpenVoice requirement.
    private const double RecommendedMinimumReferenceSeconds = 8.0;

    /// <summary>Synthesizes a varied reference passage and caches the base Piper fingerprint for voice cloning.</summary>
    public void GenerateAndCacheBaseFingerprint()
    {
        string configuredVoice = _piperConfig.Espeak.Voice ?? "en";
        string normalizedVoice = NormalizeVoiceCode(configuredVoice);
        string textToSpeak = ResolveReferenceText(normalizedVoice, out string resolvedCode);

        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine($"[AUTO-BASE] Generating baseline footprint for model language: '{configuredVoice}'...");

        if (resolvedCode == "fallback")
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine(
                $"[AUTO-BASE] No reference profile found for '{normalizedVoice}'. " +
                "Using the phonetically varied fallback passage.");
            Console.ForegroundColor = ConsoleColor.Cyan;
        }
        else if (!string.Equals(normalizedVoice, resolvedCode, StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine(
                $"[AUTO-BASE] Using reference profile '{resolvedCode}' for '{normalizedVoice}'.");
        }
        else
        {
            Console.WriteLine($"[AUTO-BASE] Using phonetically diverse reference for '{resolvedCode}'.");
        }

        if (string.Equals(resolvedCode, "chr", StringComparison.OrdinalIgnoreCase))
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine(
                "[AUTO-BASE] Cherokee uses eSpeak-ng's experimental DF frontend; " +
                "baseline pronunciation quality may vary.");
            Console.ForegroundColor = ConsoleColor.Cyan;
        }

        // Synthesize and retain the valid PCM directly instead of writing and reopening an in-memory WAV.
        int sourceRate = _piperRunner.SampleRate;
        int openVoiceRate = _openVoice.GetTargetSamplingRate();
        string phonemes = _phonemizer.GetPhonemes(textToSpeak);
        var raw = _piperRunner.SynthesizeAudioRaw(phonemes, false, true, 1.0f);
        var reference = PrepareReferenceAudio(raw, sourceRate, openVoiceRate);

        try
        {
            double referenceSeconds = (double)raw.Length / sourceRate;
            Console.WriteLine($"[AUTO-BASE] Reference audio duration: {referenceSeconds:F2} s.");

            if (referenceSeconds < RecommendedMinimumReferenceSeconds)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine(
                    $"[AUTO-BASE] Reference is shorter than Tsubaki's " +
                    $"{RecommendedMinimumReferenceSeconds:F0} s quality target. " +
                    "Tone embedding may be less representative.");
                Console.ForegroundColor = ConsoleColor.Cyan;
            }

            // Match reference WAV normalization so base and target embeddings are extracted
            // under equivalent loudness conditions.
            Span<float> samples = reference.Buffer.AsSpan(0, reference.Length);
            _audioProcessor.NormalizeLufs(samples, openVoiceRate, _clonerConfig.ReferenceAudioTargetLufs);

            var spec = _audioProcessor.GetExtractorSpectrogram(samples);
            try
            {
                var baseFingerprint = _openVoice.ExtractToneColor(spec.Buffer, spec.Frames, spec.Bins);
                _openVoice.VoiceLibrary["piper_base"] = baseFingerprint;
            }
            finally
            {
                if (spec.Buffer != null) ArrayPool<float>.Shared.Return(spec.Buffer);
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(reference.Buffer);
        }

        Console.WriteLine("[AUTO-BASE] Dynamic base footprint successfully calculated and stored in memory.");
        Console.ResetColor();
    }

    /// <summary>
    /// Consumes the rented Piper PCM, preserving the former WAV roundtrip quantization.
    /// Returns one owned buffer at the extractor rate; the caller must return it to the shared pool.
    /// </summary>
    internal static (float[] Buffer, int Length) PrepareReferenceAudio(
        (float[] Buffer, int Length) raw, int sourceRate, int targetRate)
    {
        bool transferred = false;
        try
        {
            if (raw.Length <= 0)
                throw new InvalidDataException("Piper base reference contains no PCM samples.");

            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceRate);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(targetRate);
            Span<float> samples = raw.Buffer.AsSpan(0, raw.Length);
            PiperRunner.QuantizeReferencePcm(samples);

            if (sourceRate == targetRate)
            {
                transferred = true;
                return raw;
            }

            return new AudioResampler(sourceRate, targetRate).Resample(samples);
        }
        finally
        {
            if (!transferred) ArrayPool<float>.Shared.Return(raw.Buffer);
        }
    }

    /// <summary>Chooses a reference passage by exact voice code, progressively shorter parent codes, then the fallback.</summary>
    private static string ResolveReferenceText(
        string normalizedVoice,
        out string resolvedCode)
    {
        if (BaseVoiceReferenceTexts.TryGetValue(normalizedVoice, out string? exact))
        {
            resolvedCode = normalizedVoice;
            return exact;
        }

        // Unknown regional/private-use variants progressively fall back through their BCP-47
        // parents (for example en-GB-x-custom -> en-GB -> en) instead of immediately discarding
        // every subtag as the previous Split('-')[0] implementation did.
        string candidate = normalizedVoice;

        while (true)
        {
            int separator = candidate.LastIndexOf('-');
            if (separator <= 0)
            {
                break;
            }

            candidate = candidate[..separator];

            if (BaseVoiceReferenceTexts.TryGetValue(candidate, out string? inherited))
            {
                resolvedCode = candidate;
                return inherited;
            }
        }

        resolvedCode = "fallback";
        return BaseVoiceReferenceTexts.FallbackText;
    }

    /// <summary>Normalizes voice codes to lowercase hyphenated form, defaulting empty input to English.</summary>
    private static string NormalizeVoiceCode(string voiceCode)
    {
        string normalized = voiceCode
            .Trim()
            .Replace('_', '-')
            .ToLowerInvariant();

        return string.IsNullOrWhiteSpace(normalized)
            ? "en"
            : normalized;
    }
}
