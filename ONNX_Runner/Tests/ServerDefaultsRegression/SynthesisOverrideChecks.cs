using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Endpoints;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Models.Requests;
using ONNX_Runner.Services;
using ONNX_Runner.Services.Cloning;
using ONNX_Runner.Services.Inference;
using ONNX_Runner.Services.Infrastructure;
using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;
using static TestRun;

internal static class SynthesisOverrideChecks
{
    internal static async Task Run(TestRun run)
    {
        var native = NativeAudioDependencies.Detect();
        Require(native.EspeakAvailable, "The synthesis mode requires native eSpeak NG.");
        string directory = Path.Combine(Path.GetTempPath(), "Tsubaki-Defaults-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { await Verify(run, native, directory); }
        finally { Directory.Delete(directory, true); }
    }

    private static async Task Verify(TestRun run, NativeAudioDependencies native, string directory)
    {
        string piperPath = Path.Combine(directory, "piper.onnx"), colorPath = Path.Combine(directory, "color.onnx");
        File.WriteAllBytes(piperPath, FixtureModels.Piper());
        File.WriteAllBytes(colorPath, FixtureModels.Color());
        var model = JsonSerializer.Deserialize<PiperConfig>(File.ReadAllText("Model/en_US-hfc_female-medium.onnx.json"))!;
        model.Inference = new InferenceConfig { NoiseScale = .13f, LengthScale = .2f, NoiseW = .07f };
        var mapper = new RecordingPhonemizer();
        using var piper = new PiperRunner(piperPath, model, mapper, new OnnxSettings { Cpu = { IntraOpNumThreads = 1 } },
            new HardwareSettings { ForcePiperToCpu = true }, new ModelSettings(), NullLogger<PiperRunner>.Instance);
        foreach (float speed in new[] { .25f, 1, 4 })
        foreach (float? noise in new float?[] { null, 0, .31f })
        foreach (float? durationNoise in new float?[] { null, 0, .29f })
            run.Check($"Native Piper receives model/request scales: speed={speed}, noise={noise}, noiseW={durationNoise}", () =>
            {
                var result = piper.SynthesizeAudioRaw("fixture", speed: speed, requestNoiseScale: noise, requestNoiseW: durationNoise);
                try { Require(result.Length == 3 && result.Buffer.AsSpan(0, 3).SequenceEqual(new[] { noise ?? .13f, .2f / speed, durationNoise ?? .07f }), "Model defaults or explicit zero did not reach the native scales tensor."); }
                finally { ArrayPool<float>.Shared.Return(result.Buffer); }
            });

        var tone = new ToneConfig { Data = { SamplingRate = model.Audio.SampleRate, FilterLength = 4, HopLength = 2 }, Model = { GinChannels = 2 } };
        using var openVoice = new OpenVoiceRunner(colorPath, colorPath, tone, new OnnxSettings { Cpu = { IntraOpNumThreads = 1 } }, new HardwareSettings(), NullLogger<OpenVoiceRunner>.Instance);
        openVoice.UnloadExtractor();
        openVoice.VoiceLibrary["piper_base"] = [.1f, 0];
        openVoice.VoiceLibrary["fixture"] = [0, .1f];
        using var bridge = new EspeakWrapper(Path.GetFullPath("PiperNative"), model.Espeak.Voice);
        var fallbackMapper = new PhonemeFallbackMapper(Path.Combine("PHOIBLE", "phoible.csv"), model);
        var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(model), model, fallbackMapper: fallbackMapper);
        var dsp = new DspSettings { EnableLowPassFilter = false, VolumeBoosterDb = 0 };
        var effects = new EffectsSettings();
        var cloner = new ClonerSettings { EnableCloning = true, CloneIntensity = .5f, ToneTemperature = .4f };
        var chunker = new ChunkerSettings { SentencePauseSeconds = 0, EarlySplit = false };
        var api = new ApiSettings();
        var stream = new StreamSettings { EnableStreaming = false };
        using var services = new ServiceCollection().AddSingleton(model).AddSingleton(piper).AddSingleton(phonemizer)
            .AddSingleton(openVoice).AddSingleton(new AudioProcessor(tone)).AddSingleton(dsp).AddSingleton(effects)
            .AddSingleton(cloner).AddSingleton(chunker).AddSingleton(api).AddSingleton(stream).AddSingleton(new TextChunker(chunker)).BuildServiceProvider();
        using var gate = new ConcurrencyLimiter(new() { PermitLimit = 1 });
        using var executors = new ComputeExecutors(1, 1);
        var synthesis = new SpeechSynthesisService(gate, services, native, executors, NullLogger<SpeechSynthesisService>.Instance);

        async Task<byte[]> Read(Action<SynthesisRequest>? change = null, string text = "Hello.")
        {
            var request = new SynthesisRequest { Input = text, Voice = "piper_base", Speed = 1, Format = AudioFormat.Wav, Language = "en" };
            change?.Invoke(request);
            var context = new DefaultHttpContext { RequestServices = services };
            IResult result = await synthesis.SynthesizeAsync(request, context, CancellationToken.None);
            Require(result is FileContentHttpResult, "The native fixture failed or did not return buffered WAV.");
            Require(gate.GetStatistics()?.CurrentAvailablePermits == 1, "A defaults test retained the request permit.");
            return ((FileContentHttpResult)result).FileContents.ToArray();
        }
        byte[] dry = await Read();
        foreach (float? value in new float?[] { null, 0, .5f, 1 })
            await run.CheckAsync("Pipeline volume override with flat server boost: " + value, async () =>
            {
                dsp.DefaultVolume = .3f; dsp.VolumeBoosterDb = 6;
                float[] actual = Samples(await Read(request => request.Volume = value));
                float gain = (value ?? .3f) * MathF.Pow(10, 6 / 20f);
                Match(actual, [.13f * gain, .2f * gain, .07f * gain]);
            });
        dsp.DefaultVolume = 1; dsp.VolumeBoosterDb = 0;
        await run.CheckAsync("Pitch request overrides configured pitch and restores dry PCM", async () =>
        {
            dsp.DefaultPitch = 1.3f;
            Require(!(await Read()).SequenceEqual(dry), "The pitch-default fixture did not exercise pitch processing.");
            Require((await Read(request => request.Pitch = 1)).SequenceEqual(dry), "Explicit unshifted pitch inherited the server shift.");
        });
        dsp.DefaultPitch = 1;
        effects.DefaultEffect = "Telephone";
        await run.CheckAsync("Character default is active and explicit None/zero bypass it", async () =>
        {
            Require(!(await Read()).SequenceEqual(dry), "Configured character effect did not run.");
            Require((await Read(request => request.Effect = "None")).SequenceEqual(dry) && (await Read(request => request.EffectIntensity = 0)).SequenceEqual(dry), "None or zero inherited the character default.");
        });
        effects.DefaultEffect = "None";
        effects.DefaultEnvironment = "Echo";
        effects.ExtendReverbTailOnFinish = false;
        await run.CheckAsync("Spatial default and tail booleans resolve independently", async () =>
        {
            byte[] shortTail = await Read();
            Require((await Read(request => { request.Environment = "None"; request.ExtendReverbTail = true; })).SequenceEqual(dry) &&
                (await Read(request => { request.EnvironmentIntensity = 0; request.ExtendReverbTail = true; })).SequenceEqual(dry), "None or zero inherited the spatial default.");
            byte[] extended = await Read(request => request.ExtendReverbTail = true);
            Require(extended.Length > shortTail.Length, "Explicit true did not override the disabled tail default.");
            effects.ExtendReverbTailOnFinish = true;
            Require((await Read(request => request.ExtendReverbTail = false)).SequenceEqual(shortTail), "Explicit false did not override the enabled tail default.");
        });
        effects.DefaultEnvironment = "None";
        effects.DefaultEqualizer = ["handset-class-device"];
        await run.CheckAsync("Equalizer omission/null inherits; empty request array bypasses", async () =>
        {
            byte[] inherited = await Read();
            Require(!inherited.SequenceEqual(dry), "The configured equalizer did not run.");
            Require((await Read(request => request.Equalizer = null)).SequenceEqual(inherited), "Null lost equalizer inheritance.");
            Require((await Read(request => request.Equalizer = [])).SequenceEqual(dry), "Empty equalizer array inherited configured profiles.");
        });
        await run.CheckAsync("Effects master switch blocks explicit layers and preserves volume", async () =>
        {
            effects.EnableGlobalEffects = false;
            Require((await Read(request => { request.Effect = "Telephone"; request.Environment = "Echo"; request.Equalizer = ["handset-class-device"]; })).SequenceEqual(dry), "Request controls bypassed the effects master switch.");
            Require(!(await Read(request => request.Volume = .5f)).SequenceEqual(dry), "The effects master switch blocked independent volume.");
        });
        effects.EnableGlobalEffects = true; effects.DefaultEqualizer = [];
        dsp.DefaultSampleRate = 8000;
        await run.CheckAsync("Output rate omission inherits while zero bypasses the server rate", async () =>
        {
            Require(BitConverter.ToInt32(await Read(), 24) == 8000, "Omission ignored DefaultSampleRate.");
            Require((await Read(request => request.SampleRate = 0)).SequenceEqual(dry), "Zero did not restore the model rate and original PCM.");
            Require(BitConverter.ToInt32(await Read(request => request.SampleRate = 16000), 24) == 16000, "Explicit output rate did not override the server default.");
        });
        dsp.DefaultSampleRate = 0;
        foreach (float? intensity in new float?[] { null, 0, .5f, 1 })
        foreach (float? temperature in new float?[] { null, .2f, .6f })
            await run.CheckAsync($"Native clone inputs: intensity={intensity}, temperature={temperature}", async () =>
            {
                byte[] actual = await Read(request => { request.Voice = "fixture"; request.CloneIntensity = intensity; request.ToneTemperature = temperature; });
                if (intensity == 0) { Require(actual.SequenceEqual(dry), "Zero clone intensity did not bypass conversion."); return; }
                float amount = intensity ?? .5f;
                Match(Samples(actual), [.1f * MathF.Cos(amount * MathF.PI / 2), .1f * MathF.Sin(amount * MathF.PI / 2), temperature ?? .4f]);
            });
        await run.CheckAsync("Cloning toggle blocks voice/tau/intensity requests", async () =>
        {
            cloner.EnableCloning = false;
            Require((await Read(request => { request.Voice = "fixture"; request.CloneIntensity = 1; request.ToneTemperature = .6f; request.LowPassQFactor = .3f; })).SequenceEqual(dry), "A request bypassed the cloning switch.");
            cloner.EnableCloning = true;
        });
        await run.CheckAsync("Clone cleanup Q overrides defaults only while cloning/filter are active", async () =>
        {
            dsp.EnableLowPassFilter = true; dsp.LowPassCutoffFrequency = 2500; dsp.LowPassQFactor = .6f;
            byte[] configured = await Read(request => request.Voice = "fixture");
            Require((await Read(request => { request.Voice = "fixture"; request.LowPassQFactor = .6f; })).SequenceEqual(configured), "Explicit default Q differed from inherited Q.");
            Require(!(await Read(request => { request.Voice = "fixture"; request.LowPassQFactor = .3f; })).SequenceEqual(configured), "Explicit Q did not reach clone cleanup.");
            Require((await Read(request => request.LowPassQFactor = .3f)).SequenceEqual(dry), "Clone-only Q changed the base voice.");
            dsp.EnableLowPassFilter = false;
        });
        const string clause = "This is a sufficiently long opening clause, and this is a complete following clause in the same sentence.";
        await run.CheckAsync("Early split request true/false overrides both server defaults", async () =>
        {
            byte[] regular = await Read(request => request.EarlySplit = false, clause);
            byte[] early = await Read(request => request.EarlySplit = true, clause);
            Require(early.Length > regular.Length, "The early-split fixture did not create a separate opening chunk.");
            chunker.EarlySplit = true;
            Require((await Read(text: clause)).SequenceEqual(early) && (await Read(request => request.EarlySplit = false, clause)).SequenceEqual(regular), "False/omission resolved the enabled early-split default incorrectly.");
            chunker.EarlySplit = false;
            Require((await Read(text: clause)).SequenceEqual(regular), "Omission ignored the disabled early-split default.");
        });
        await run.CheckAsync("Sentence pause and speed affect only the configured time budget", async () =>
        {
            chunker.SentencePauseSeconds = .1f;
            int ordinary = Samples(await Read(text: "Hello. Hello.")).Length;
            int fast = Samples(await Read(request => request.Speed = 2, "Hello. Hello.")).Length;
            Require(ordinary - fast == 2 * (int)(model.Audio.SampleRate * .1f) - 2 * (int)(model.Audio.SampleRate * .05f), "Sentence pauses ignored configured duration or request speed.");
            chunker.SentencePauseSeconds = 0;
        });
        await run.CheckAsync("MaxTextLength truncates both request shape and generated chunks", async () =>
        {
            api.MaxTextLength = 6;
            SynthesisRequest? sent = null;
            byte[] limited = await Read(request => { request.Input = "Hello. Hello."; sent = request; });
            Require(sent?.Input == "Hello." && limited.SequenceEqual(dry), "Configured text limit did not truncate the second sentence.");
            api.MaxTextLength = 0;
        });
        foreach (string atom in new[] { "\U0001F600", "\U0001F469\U0001F3FD\u200D\U0001F4BB", "a\u0301", "\U0001F1FA\U0001F1E6" })
            await run.CheckAsync("Synthesis input limit retains one complete text element: " + atom.Length, async () =>
            {
                api.MaxTextLength = 1;
                try
                {
                    SynthesisRequest? sent = null;
                    _ = await Read(request => { request.Input = atom + atom; sent = request; });
                    string actual = mapper.LastPhonemes;
                    Require(sent?.Input == atom && actual == phonemizer.GetPhonemes(atom, "en"),
                        "Synthesis split a text element or changed its retained pronunciation.");
                }
                finally { api.MaxTextLength = 0; }
            });
        await run.CheckAsync("An empty limited raw block is rejected before acquiring the synthesis permit", async () =>
        {
            api.MaxTextLength = 1;
            try
            {
                IResult result = await synthesis.SynthesizeAsync(new SynthesisRequest
                {
                    Input = "[[abc]]", Voice = "piper_base", Speed = 1, Format = AudioFormat.Wav
                }, new DefaultHttpContext { RequestServices = services }, CancellationToken.None);
                Require(result is IStatusCodeHttpResult { StatusCode: 400 } && gate.GetStatistics()?.CurrentAvailablePermits == 1,
                    "An empty limited request entered synthesis or retained the permit.");
            }
            finally { api.MaxTextLength = 0; }
        });
        foreach (string text in new[]
        {
            "https://example.com/" + string.Join('/', Enumerable.Repeat("component", 45)) + "?q=one&value=two.",
            "C:\\Users\\" + string.Join('\\', Enumerable.Repeat("component", 45)) + "\\config.prod.json.",
            string.Join('_', Enumerable.Repeat("identifier", 45)) + ".",
            string.Join('+', Enumerable.Repeat("value", 70)) + "."
        })
            await run.CheckAsync("Synthesis preserves technical pronunciation across continuation chunks: " + text[..12], async () =>
            {
                mapper.Fragments.Clear();
                byte[] wave = await Read(text: text);
                Require(wave.Length > 44 && mapper.Fragments.Count > 1, "A long technical block did not pass through multiple native synthesis calls.");
                Require(string.Concat(mapper.Fragments.Select(f => f.Text)) == phonemizer.GetPhonemes(text, "en"),
                    "The full synthesis pipeline changed technical symbol names, pronunciation or word boundaries.");
                Require(mapper.Fragments.Take(mapper.Fragments.Count - 1).All(f => !f.Finished) && mapper.Fragments[^1].Finished,
                    "A technical continuation introduced a sentence pause or lost the real final boundary.");
            });
        await run.CheckAsync("Forced pronunciation reaches the phonemizer and cannot alter stored defaults", async () =>
        {
            string before = JsonSerializer.Serialize(new { dsp, effects, cloner, chunker, api, stream, model.Inference });
            await Read(request => request.Language = "en");
            string english = mapper.LastPhonemes;
            await Read(request => request.Language = "fr");
            Require(mapper.LastPhonemes != english, "Forced language did not reach the phonemizer.");
            Require(JsonSerializer.Serialize(new { dsp, effects, cloner, chunker, api, stream, model.Inference }) == before, "A request mutated server defaults.");
        });

        foreach (var (text, flags) in new (string, (bool Continuation, bool Finished)[])[]
        {
            ("Hello.", [(false, true)]), ("hello.", [(true, true)]),
            ("[[h\u0259\u02C8lo\u028A.]]", [(false, true)]),
            ("[[h\u0259\u02C8lo\u028A]]", [(false, true)]),
            ("Say [[h\u0259\u02C8lo\u028A.]] then continue", [(false, false)]),
            ("[[h\u0259\u02C8lo\u028A.]] then continue", [(false, false)]),
            ("First. [[h\u0259\u02C8lo\u028A.]]", [(false, true), (false, false)]),
            ("First. [[h\u0259\u02C8lo\u028A.]]. Next.", [(false, true), (false, true), (false, true)]),
            ("First, [[h\u0259\u02C8lo\u028A.]] continues.", [(false, true)])
        })
            await run.CheckAsync("Synthesis carries raw context into model flags: " + text, async () =>
            {
                mapper.Fragments.Clear();
                _ = await Read(text: text);
                Require(mapper.Fragments.Select(f => (f.Continuation, f.Finished)).SequenceEqual(flags),
                    "The synthesis pipeline inferred prose case or sentence completion from internal phonemes.");
            });

        foreach (string text in new[]
        {
            "[[" + string.Join(' ', Enumerable.Repeat("h\u0259\u02C8lo\u028A.", 80)) + "]]",
            "[[" + string.Join(' ', Enumerable.Repeat("?!", 100)) + "]]",
            "[[" + string.Join(' ', Enumerable.Repeat("h\u0259\u02C8lo\u028A.", 80)) + new string(' ', 250) + "]]"
        })
            await run.CheckAsync("Synthesis completes a long raw utterance only after its last phonetic fragment: " + text.Length, async () =>
            {
                mapper.Fragments.Clear();
                _ = await Read(text: text);
                Require(mapper.Fragments.Count > 1 && !mapper.Fragments[0].Continuation &&
                    mapper.Fragments.Skip(1).All(f => f.Continuation), "An emergency IPA cut started a new thought.");
                Require(mapper.Fragments[^1].Finished && mapper.Fragments.Take(mapper.Fragments.Count - 1).All(f => !f.Finished),
                    "An internal syllable dot finished a sentence or silent trailing whitespace swallowed completion.");
            });

        await run.CheckAsync("An early prose cut carries continuation through an IPA insertion", async () =>
        {
            mapper.Fragments.Clear();
            _ = await Read(request => request.EarlySplit = true, "First, [[h\u0259\u02C8lo\u028A.]] continues.");
            Require(mapper.Fragments.Select(f => (f.Continuation, f.Finished)).SequenceEqual([(false, false), (true, true)]),
                "An early clause cut or raw insertion reset the sentence context.");
        });

        await run.CheckAsync("A raw whitespace tail keeps outside punctuation on its original sentence", async () =>
        {
            mapper.Fragments.Clear();
            _ = await Read(text: "[[" + string.Join(' ', Enumerable.Repeat("h\u0259\u02C8lo\u028A", 80)) +
                new string(' ', 250) + "]]. Next.");
            Require(mapper.Fragments.Count > 2 && mapper.Fragments.Count(f => f.Finished) == 2 &&
                mapper.Fragments[^1] is { Continuation: false, Finished: true },
                "Outside punctuation was lost, split into another thought or detached from its semantic sentence.");
        });

        foreach (string text in new[] { "Hello world.", "Can you hear me?", "Read config.prod.json." })
            await run.CheckAsync("Phonemize endpoint replay preserves the synthesis stream and context: " + text, async () =>
            {
                mapper.Fragments.Clear();
                byte[] direct = await Read(text: text);
                var expected = mapper.Fragments.ToArray();
                IResult response = await PhonemizeEndpoint.HandlePhonemizeRequest(new PhonemizeRequest { Input = text },
                    phonemizer, api, services.GetRequiredService<TextChunker>(), executors);
                Require(response is IValueHttpResult, "The phonemize endpoint did not return a JSON value.");
                string body = JsonSerializer.Serialize(((IValueHttpResult)response).Value);
                using var json = JsonDocument.Parse(body);
                string raw = "[[" + json.RootElement.GetProperty("phonemes").GetString() + "]]";
                mapper.Fragments.Clear();
                byte[] replay = await Read(text: raw);
                Require(mapper.Fragments.SequenceEqual(expected) && replay.SequenceEqual(direct),
                    "Replaying the endpoint's phonemes changed the model stream, context or WAV output.");
            });

        foreach (var (text, language) in new[] { ("chat.", "fr-be"), ("schedule.", "en-gb-x-rp") })
            await run.CheckAsync($"Forced phonemization matches the synthesis IPA: {language}", async () =>
            {
                mapper.Fragments.Clear();
                await Read(request => request.Language = language, text);
                var expected = mapper.Fragments.ToArray();
                string ipa = await Phonemize(phonemizer, text, language);
                Require(ipa.Length > 0 && expected.Length == 1 && expected[0].Text == ipa,
                    "The forced endpoint pronunciation differed from the IPA used for synthesis.");
                mapper.Fragments.Clear();
                await Read(text: "[[" + ipa + "]]");
                Require(mapper.Fragments.Select(fragment => fragment.Text).SequenceEqual(expected.Select(fragment => fragment.Text)),
                    "Replaying forced IPA changed the phoneme text.");
                // The plain IPA response does not encode contextual continuation flags.
                run.Evidence.Add(new { Language = language, Ipa = ipa, Direct = expected.Select(fragment => new
                    { fragment.Continuation, fragment.Finished }).ToArray(), Replay = mapper.Fragments.Select(fragment => new
                    { fragment.Continuation, fragment.Finished }).ToArray() });
            });

        foreach (bool detector in new[] { false, true })
        {
            var routed = detector
                ? new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(model), model,
                    new MixedLanguagePhonemizer(new PhonemizerSettings { SupportedLanguages = ["en", "fr", "uk"] },
                        model.Espeak.Voice, NullLogger<MixedLanguagePhonemizer>.Instance), fallbackMapper)
                : phonemizer;
            const string text = "chat";
            await run.CheckAsync($"Native phonemize endpoint selects distinct pronunciation; detector={detector}", async () =>
            {
                string english = await Phonemize(routed, text, "en");
                string french = await Phonemize(routed, text, " FR-BE ");
                Require(english.Length > 0 && french.Length > 0 && english != french,
                    "The real eSpeak language override did not change pronunciation.");
                Require(english == routed.GetPhonemes(text, "en") && french == routed.GetPhonemes(text, "fr-be"),
                    "Native pronunciation differed from the shared phonemizer.");
            });
            await run.CheckAsync($"Native regional French fallback; detector={detector}", async () =>
            {
                string expected = bridge.TryGetIpaPhonemes(text, "fr-ca", out _) ? "fr-ca" : "fr";
                Require(await Phonemize(routed, text, "fr-ca") == routed.GetPhonemes(text, expected),
                    "A Canadian French request did not use the available regional or base voice.");
            });
            foreach (var (language, expected) in new (string?, string?)[]
            {
                (null, null), (" AUTO ", null), ("  ", null), ("uk", "uk"), ("en-gb-x-rp", "en-gb-x-rp"),
                ("zz-tsubaki-unavailable", "en-us"), ("fr-tsubaki-unavailable", "fr")
            })
                await run.CheckAsync($"Native phonemize endpoint language={language ?? "(omitted)"}; detector={detector}", async () =>
                    Require(await Phonemize(routed, text, language) == routed.GetPhonemes(text, expected),
                        "The endpoint changed automatic routing, explicit pronunciation or native fallback."));
        }

        foreach (var (requested, effective) in new[] { ("fr-tsubaki-unavailable", "fr"), ("zz-tsubaki-unavailable", "en-us") })
            await run.CheckAsync($"Native language cascade matches synthesis and phonemization: {requested} -> {effective}", async () =>
            {
                const string text = "Chat. Read config.prod.json. Chat.";
                mapper.Fragments.Clear();
                byte[] expectedWave = await Read(request => request.Language = effective, text);
                var expected = mapper.Fragments.ToArray();
                mapper.Fragments.Clear();
                byte[] actualWave = await Read(request => request.Language = requested, text);
                Require(expected.Length > 1 && mapper.Fragments.SequenceEqual(expected) && actualWave.SequenceEqual(expectedWave),
                    "Language fallback changed the resulting model input, continuation or waveform.");
                string expectedIpa = await Phonemize(phonemizer, text, effective);
                Require(expectedIpa.Trim().Length > 0 && await Phonemize(phonemizer, text, requested) == expectedIpa,
                    "The phonemize endpoint and synthesis did not share the same cascade.");
                run.Evidence.Add(new { RequestedLanguage = requested, EffectiveLanguage = effective, Ipa = expectedIpa,
                    Chunks = expected.Length });
            });

        async Task<string> Phonemize(UnifiedPhonemizer routed, string text, string? language)
        {
            IResult response = await PhonemizeEndpoint.HandlePhonemizeRequest(new PhonemizeRequest { Input = text, Language = language },
                routed, api, services.GetRequiredService<TextChunker>(), executors);
            Require(response is IStatusCodeHttpResult { StatusCode: 200 } && response is IValueHttpResult,
                "The native phonemize endpoint did not return HTTP 200.");
            var body = JsonSerializer.SerializeToElement(((IValueHttpResult)response).Value);
            Require(body.GetProperty("text").GetString() == text, "The language override changed the response text.");
            return body.GetProperty("phonemes").GetString()!;
        }
    }

    private static float[] Samples(byte[] wave) => MemoryMarshal.Cast<byte, short>(wave.AsSpan(44)).ToArray().Select(sample => sample / 32767f).ToArray();
    private static void Match(float[] actual, float[] expected)
    {
        Require(actual.Length == expected.Length, $"Unexpected fixture duration: {actual.Length} instead of {expected.Length}.");
        Require(actual.Zip(expected).All(pair => Math.Abs(pair.First - pair.Second) < 4f / 32767), "Resolved controls did not reach native inference or final output gain.");
    }
    private sealed class RecordingPhonemizer : IPhonemizer
    {
        internal string LastPhonemes { get; private set; } = "";
        internal List<(string Text, bool Continuation, bool Finished)> Fragments { get; } = [];
        public long[] PhonemesToIds(string phonemes, bool isContinuation = false, bool isFinished = true)
        {
            LastPhonemes = phonemes;
            Fragments.Add((phonemes, isContinuation, isFinished));
            return [1, 2, 3];
        }
    }
}
