using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Models.Requests;
using ONNX_Runner.Services.Cloning;
using ONNX_Runner.Services.Inference;
using ONNX_Runner.Services.Synthesis;
using ONNX_Runner.Services.Infrastructure;
using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;

internal static class RealModelChecks
{
    internal static async Task Run(string directory, Func<string, Func<Task>, Task> check)
    {
        var piperConfig = JsonSerializer.Deserialize<PiperConfig>(File.ReadAllText(Path.Combine(directory, "piper.onnx.json")))!;
        var tone = JsonSerializer.Deserialize<ToneConfig>(File.ReadAllText(Path.Combine(directory, "tone_config.json")))!;
        var settings = new OnnxSettings { Cpu = { IntraOpNumThreads = 4, InterOpNumThreads = 1 } };
        var hardware = new HardwareSettings { ForcePiperToCpu = true, MaxConcurrentCpuRequests = 3 };
        using var piper = new PiperRunner(Path.Combine(directory, "piper.onnx"), piperConfig,
            new PiperPhonemizer(piperConfig, NullLogger<PiperPhonemizer>.Instance), settings,
            hardware, new ModelSettings(), NullLogger<PiperRunner>.Instance);
        using var openVoice = new OpenVoiceRunner(Path.Combine(directory, "tone_extract.onnx"),
            Path.Combine(directory, "tone_color.onnx"), tone, settings, hardware, NullLogger<OpenVoiceRunner>.Instance);
        var processor = new AudioProcessor(tone);
        string[] phrases = ["h\u0259\u02C8lo\u028A w\u02C8\u025C\u02D0ld.", "\u00F0\u026As \u026Az \u0259 \u0283\u02C8\u0254\u02D0\u0279t t\u02C8\u025Bst.",
            "wi\u02D0 k\u0259n h\u02C8\u026A\u0279 \u00F0\u0259 v\u02C8\u0254\u026As."];
        foreach (var (name, text) in new[] { ("piper_base", phrases[0]), ("voice_a", phrases[1]), ("voice_b", phrases[2]) })
        {
            var raw = piper.SynthesizeAudioRaw(text, requestNoiseScale: 0, requestNoiseW: 0);
            try
            {
                var input = new ONNX_Runner.Services.Audio.AudioResampler(piperConfig.Audio.SampleRate, tone.Data.SamplingRate)
                    .Resample(raw.Buffer.AsSpan(0, raw.Length));
                try
                {
                    processor.NormalizeLufs(input.Buffer.AsSpan(0, input.Length), tone.Data.SamplingRate);
                    openVoice.VoiceLibrary[name] = openVoice.ExtractToneColor(
                        processor.GetMagnitudeSpectrogram(input.Buffer.AsSpan(0, input.Length)));
                }
                finally { ArrayPool<float>.Shared.Return(input.Buffer); }
            }
            finally { ArrayPool<float>.Shared.Return(raw.Buffer); }
        }
        openVoice.UnloadExtractor();

        // Only explicit IPA is supplied: constructing native eSpeak is unnecessary for these model/pipeline checks.
        var espeak = (EspeakWrapper)RuntimeHelpers.GetUninitializedObject(typeof(EspeakWrapper));
        var punctuation = new DynamicPunctuationMapper(piperConfig);
        var phonemizer = new UnifiedPhonemizer(espeak, punctuation, piperConfig,
            settings: new PhonemizerSettings { UseLanguageDetector = false });
        string longInput = string.Join(" ", Enumerable.Range(0, 9).Select(i => "[[" + phrases[i % phrases.Length] + "]]"));

        SynthesisContext Context(bool parallel, string? input = null, string voice = "voice_a", float pitch = 1,
            bool effects = false, bool clone = true, int rate = 0)
        {
            var chunker = new ChunkerSettings { MaxChunkLength = 50, EarlySplit = true, SentencePauseSeconds = .025f };
            int outputRate = clone ? tone.Data.SamplingRate : piperConfig.Audio.SampleRate;
            return new SynthesisContext
            {
                Request = new SynthesisRequest
                {
                    Input = input ?? longInput, Voice = voice, Format = AudioFormat.Wav, Speed = 1,
                    NoiseScale = 0, NoiseW = 0, ToneTemperature = 0, Pitch = pitch,
                    Effect = effects ? "Telephone" : "None", Environment = effects ? "LivingRoom" : "None",
                    EffectIntensity = .6f, EnvironmentIntensity = .4f
                },
                PiperConfig = piperConfig, PiperRunner = piper, Phonemizer = phonemizer,
                ClonerConfig = new ClonerSettings { ParallelChunks = parallel },
                DspConfig = new DspSettings { EnableLowPassFilter = true, VolumeBoosterDb = 0 },
                EffectsConfig = new EffectsSettings { EnableGlobalEffects = effects }, ChunkerConfig = chunker,
                TextChunker = new TextChunker(chunker, punctuation.Rules, piperConfig.PhonemeIdMap),
                CanClone = clone, OpenVoice = openVoice, AudioProc = processor, AudioFormat = AudioFormat.Wav,
                OutSampleRate = outputRate, ProcessingSampleRate = outputRate,
                FinalSampleRate = rate > 0 ? rate : outputRate, EnforceSampleRate = rate > 0,
                DisplaySampleRate = rate > 0 ? rate : outputRate
            };
        }
        using var executors = new ComputeExecutors(3, 1, openVoice.CloningGate.Capacity);
        async Task<byte[]> Generate(SynthesisContext context)
        {
            using var output = new MemoryStream();
            using var execution = executors.Enter();
            await AudioGenerationPipeline.GenerateAsync(context, output, false, execution, default);
            return output.ToArray();
        }

        await check("The CPU cloner uses its own hardware budget", () =>
        {
            if (openVoice.IsUsingGPU || openVoice.CloningGate.Capacity != Math.Min(3, Environment.ProcessorCount))
                throw new InvalidOperationException("The CPU cloner inherited a GPU or Piper-only limit.");
            return Task.CompletedTask;
        });

        foreach (var (name, input, pitch, effects, clone, rate) in new[]
        {
            ("one IPA block", "[[" + phrases[0] + "]]", 1f, false, true, 0),
            ("long IPA with early splits and pauses", longInput, 1f, false, true, 0),
            ("pitch state and its final tail", "[[" + string.Join(" ", phrases).TrimEnd('.') + "]]", 1.2f, false, true, 0),
            ("ordered effects, reverb, filter and resampling", longInput, 1f, true, true, 44100),
            ("base-voice bypass", longInput, 1f, false, false, 0)
        })
        {
            await check("Real models preserve PCM: " + name, async () =>
            {
                byte[] serial = await Generate(Context(false, input, pitch: pitch, effects: effects, clone: clone, rate: rate));
                byte[] parallel = await Generate(Context(true, input, pitch: pitch, effects: effects, clone: clone, rate: rate));
                if (serial.Length <= 44 || !serial.AsSpan().SequenceEqual(parallel))
                    throw new InvalidOperationException("Parallel cloning changed the encoded PCM.");
            });
        }

        await check("Real concurrent voices retain their own fingerprints and DSP", async () =>
        {
            byte[] a = await Generate(Context(false));
            byte[] b = await Generate(Context(false, voice: "voice_b"));
            byte[][] actual = await Task.WhenAll(Generate(Context(true)), Generate(Context(true, voice: "voice_b")));
            if (a.AsSpan().SequenceEqual(b) || !a.AsSpan().SequenceEqual(actual[0]) || !b.AsSpan().SequenceEqual(actual[1]))
                throw new InvalidOperationException("Voice data or audio order crossed requests.");
        });

        await check("An output failure drains parallel native work before the request exits", async () =>
        {
            using var output = new FailingOutput();
            using var execution = executors.Enter();
            try
            {
                await AudioGenerationPipeline.GenerateAsync(Context(true), output, false, execution, default);
                throw new InvalidOperationException("The output failure was ignored.");
            }
            catch (IOException) { }
            byte[] healthy = await Generate(Context(true));
            if (healthy.Length <= 44) throw new InvalidOperationException("Output failure leaked the cloning budget.");
        });

        // Report comparable full-pipeline times after model and pipeline warmup, without asserting a speedup.
        foreach (bool parallel in new[] { false, true })
        {
            var clock = Stopwatch.StartNew();
            byte[] data = await Generate(Context(parallel));
            Console.WriteLine(JsonSerializer.Serialize(new { RealModels = true, ParallelChunks = parallel,
                GenerationMs = clock.Elapsed.TotalMilliseconds, Bytes = data.Length, Slots = openVoice.CloningGate.Capacity }));
        }
    }

    private sealed class FailingOutput : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Position > 44) throw new IOException("Injected output failure.");
            base.Write(buffer, offset, count);
        }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (Position > 44) throw new IOException("Injected output failure.");
            base.Write(buffer);
        }
    }
}
