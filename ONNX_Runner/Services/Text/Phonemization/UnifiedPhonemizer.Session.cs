using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization.Adaptation;
using LanguageToken = ONNX_Runner.Models.Text.TextChunk;

namespace ONNX_Runner.Services.Text.Phonemization;

public partial class UnifiedPhonemizer
{
    /// <summary>Creates isolated language state for ordered audio chunks of one request.</summary>
    internal Session CreateSession(string input, string? forcedLanguage = null) => new(this, input, forcedLanguage);

    internal sealed class Session(UnifiedPhonemizer owner, string input, string? forcedLanguage)
    {
        private readonly bool _automatic = owner._mixedPhonemizer != null &&
            string.IsNullOrWhiteSpace(forcedLanguage);
        private MixedLanguagePhonemizer.SentenceAnalysis? _analysis;
        private int _nextSentenceStart;
        private bool _insideQuote;
        private ReadOnlyMemory<char> _technicalSource;
        private List<LanguageToken>? _technicalTokens;
        private int _technicalPosition, _technicalTokenIndex, _technicalTokenOffset;
        private char? _technicalLastPhoneme;

        /// <summary>Shares context across continuations and releases it on the chunker's real sentence boundary.</summary>
        internal PhonemeSequence GetSequence(TextChunker.TextChunk chunk)
        {
            if (string.IsNullOrWhiteSpace(chunk.Text)) return new(string.Empty);
            ReadOnlySpan<char> text = chunk.Text.AsSpan().Trim();
            // A size-limited raw whitespace tail can follow its last spoken fragment.
            // Preserve its payload without consuming another semantic sentence.
            if (PhonemeBlockRecognizer.TryGetAt(text, 0, out var block) && block.End == text.Length &&
                text[block.ContentStart..block.ContentEnd].IsWhiteSpace())
                return owner.ProcessText(chunk.Text, forcedLanguage, true);
            if (_automatic && !EnsureSentence()) throw new InvalidOperationException("No semantic sentence remains for this audio chunk.");

            var result = chunk.Technical is { } fragment
                ? ProcessTechnicalFragment(chunk.Text, fragment)
                : owner.ProcessText(chunk.Text, forcedLanguage, true, _analysis);
            if (_analysis != null) _insideQuote = _analysis.InsideQuote;
            if (chunk.IsSentenceFinished) _analysis = null;
            return result;
        }

        /// <summary>Retains one language decision for the complete source span across its audio fragments.</summary>
        private PhonemeSequence ProcessTechnicalFragment(string text, TextChunker.TechnicalFragment fragment)
        {
            var output = new PhonemeOutput(Math.Max(64, text.Length * 2), true);
            try
            {
                if (fragment.PrefixLength > 0)
                    output.Append(owner.ProcessText(text[..fragment.PrefixLength], forcedLanguage, true, _analysis));

                if (_technicalTokens == null || !_technicalSource.Equals(fragment.Source))
                {
                    _technicalSource = fragment.Source;
                    string original = fragment.Source.ToString();
                    if (owner._mixedPhonemizer != null)
                        _technicalTokens = owner._mixedPhonemizer.ProcessTextToLanguageTokens(original, forcedLanguage, _analysis);
                    else
                    {
                        _technicalTokens = [];
                        owner.AddFallbackTokens(original, owner.ResolveFallbackLanguage(forcedLanguage), _technicalTokens);
                    }
                    _technicalPosition = _technicalTokenIndex = _technicalTokenOffset = 0;
                    _technicalLastPhoneme = null;
                }
                if (_technicalPosition != fragment.Offset)
                    throw new InvalidOperationException("Technical fragments must retain their original source order.");

                var parts = new List<LanguageToken>(4);
                int remaining = fragment.Length;
                while (remaining > 0)
                {
                    if (_technicalTokenIndex >= _technicalTokens.Count)
                        throw new InvalidOperationException("Technical language tokens do not cover the source fragment.");
                    LanguageToken token = _technicalTokens[_technicalTokenIndex];
                    int take = Math.Min(remaining, token.Text.Length - _technicalTokenOffset);
                    if (take > 0)
                        parts.Add(token with { Text = token.Text.Substring(_technicalTokenOffset, take) });
                    remaining -= take;
                    _technicalPosition += take;
                    _technicalTokenOffset += take;
                    if (_technicalTokenOffset == token.Text.Length) { _technicalTokenIndex++; _technicalTokenOffset = 0; }
                }

                var body = new PhonemeOutput(Math.Max(64, fragment.Length * 2), true);
                try
                {
                    owner.AppendTokens(parts, ref body);
                    var sequence = body.Build();
                    if (sequence.Text.Length > 0)
                    {
                        if (_technicalLastPhoneme is { } previous && EspeakPhonemePartJoiner.NeedsSeparator(previous, sequence.Text[0]))
                            output.Append(" ");
                        output.Append(sequence);
                        _technicalLastPhoneme = sequence.Text[^1];
                    }
                }
                finally { body.Dispose(); }

                int suffixStart = fragment.PrefixLength + fragment.Length;
                if (suffixStart < text.Length)
                    output.Append(owner.ProcessText(text[suffixStart..], forcedLanguage, true, _analysis));
                if (_technicalPosition == fragment.Source.Length)
                {
                    _technicalTokens = null;
                    _technicalSource = default;
                }
                return output.Build();
            }
            finally { output.Dispose(); }
        }

        /// <summary>Keeps direct phonemization on the same semantic boundaries without adding audio-size cuts.</summary>
        internal PhonemeSequence ProcessRequest(bool captureAdaptations, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int end = owner.FindSentenceEnd(input, 0, out _);
            if (end == input.Length)
                return owner.ProcessText(input, forcedLanguage, captureAdaptations,
                    _automatic ? new MixedLanguagePhonemizer.SentenceAnalysis(input.AsMemory()) : null, cancellationToken);

            var output = new PhonemeOutput(Math.Max(64, input.Length * 2), captureAdaptations);
            try
            {
                int start = 0;
                while (start < input.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var source = input.AsMemory(start, end - start);
                    if (source.Span.IsWhiteSpace())
                    {
                        output.Append(owner._punctuationMapper.Normalize(source.ToString()));
                    }
                    else
                    {
                        var analysis = _automatic
                            ? new MixedLanguagePhonemizer.SentenceAnalysis(source, _insideQuote)
                            : null;
                        output.Append(owner.ProcessText(source.ToString(), forcedLanguage, captureAdaptations, analysis, cancellationToken));
                        if (analysis != null) _insideQuote = analysis.InsideQuote;
                    }
                    start = end;
                    if (start < input.Length) end = owner.FindSentenceEnd(input, start, out _);
                }
                cancellationToken.ThrowIfCancellationRequested();
                return output.Build();
            }
            finally { output.Dispose(); }
        }

        /// <summary>Retains original source memory and defers Lingua until local evidence needs context.</summary>
        private bool EnsureSentence()
        {
            if (_analysis != null) return true;
            while (_nextSentenceStart < input.Length)
            {
                int start = _nextSentenceStart;
                _nextSentenceStart = owner._mixedPhonemizer!.FindSentenceEnd(input, start, out _);
                var source = input.AsMemory(start, _nextSentenceStart - start);
                if (source.Span.IsWhiteSpace()) continue;

                _analysis = new MixedLanguagePhonemizer.SentenceAnalysis(source, _insideQuote);
                return true;
            }
            return false;
        }
    }
}
