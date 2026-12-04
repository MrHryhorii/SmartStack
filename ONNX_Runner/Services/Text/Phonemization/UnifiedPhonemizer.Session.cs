using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization.Adaptation;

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

        /// <summary>Shares context across continuations and releases it on the chunker's real sentence boundary.</summary>
        internal PhonemeSequence GetSequence(TextChunker.TextChunk chunk)
        {
            if (string.IsNullOrWhiteSpace(chunk.Text)) return new(string.Empty);
            if (!_automatic) return owner.ProcessText(chunk.Text, forcedLanguage, true);
            if (!EnsureSentence()) throw new InvalidOperationException("No semantic sentence remains for this audio chunk.");

            var result = owner.ProcessText(chunk.Text, forcedLanguage, true, _analysis);
            _insideQuote = _analysis!.InsideQuote;
            if (chunk.IsSentenceFinished) _analysis = null;
            return result;
        }

        /// <summary>Keeps direct phonemization on the same semantic boundaries without adding audio-size cuts.</summary>
        internal PhonemeSequence ProcessRequest(bool captureAdaptations)
        {
            int end = owner.FindSentenceEnd(input, 0, out _);
            if (end == input.Length)
                return owner.ProcessText(input, forcedLanguage, captureAdaptations,
                    _automatic ? new MixedLanguagePhonemizer.SentenceAnalysis(input.AsMemory()) : null);

            var output = new PhonemeOutput(Math.Max(64, input.Length * 2), captureAdaptations);
            try
            {
                int start = 0;
                while (start < input.Length)
                {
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
                        output.Append(owner.ProcessText(source.ToString(), forcedLanguage, captureAdaptations, analysis));
                        if (analysis != null) _insideQuote = analysis.InsideQuote;
                    }
                    start = end;
                    if (start < input.Length) end = owner.FindSentenceEnd(input, start, out _);
                }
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
