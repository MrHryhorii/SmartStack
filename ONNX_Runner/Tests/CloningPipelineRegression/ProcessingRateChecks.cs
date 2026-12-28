using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Models.Requests;
using ONNX_Runner.Services.Audio;
using ONNX_Runner.Services.Audio.Encoding;
using ONNX_Runner.Services.Audio.Levels;
using ONNX_Runner.Services.Audio.Spatial;
using ONNX_Runner.Services.Inference;
using ONNX_Runner.Services.Synthesis;
using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;

internal static class ProcessingRateChecks
{
    // The fixture returns 1009 samples at 0.25 amplitude for each inference call.
    private const string Model = "CAg65gEKOAoFc2hhcGUSBm91dHB1dCIPQ29uc3RhbnRPZlNoYXBlKhYKBXZhbHVlKgoIARABSgQAAIA+oAEEEhdwcm9jZXNzaW5nX3JhdGVfZml4dHVyZSolCAMQB0IFc2hhcGVKGAEAAAAAAAAAAQAAAAAAAADxAwAAAAAAAFoYCgVpbnB1dBIPCg0IBxIJCgIIAQoDEgFOWhsKDWlucHV0X2xlbmd0aHMSCgoICAcSBAoCCAFaFAoGc2NhbGVzEgoKCAgBEgQKAggDYh0KBm91dHB1dBITChEIARINCgIIAQoCCAEKAwjxB0ICEA0=";
    private const int FramesPerChunk = 1009;
    private const float Amplitude = .25f;
    private const float Intensity = .7f;

    internal static async Task Run(Func<string, Func<Task>, Task> check)
    {
        string directory = Directory.CreateTempSubdirectory("Tsubaki-ProcessingRate-").FullName;
        try
        {
            string modelPath = Path.Combine(directory, "piper.onnx");
            File.WriteAllBytes(modelPath, Convert.FromBase64String(Model));
            await check("DSP input upsampling preserves continuation joins and echo", () =>
                Verify(modelPath, 22050, 0f, SpatialEnvironment.Echo));
            await check("DSP input downsampling preserves sentence pauses and room state", () =>
                Verify(modelPath, 32000, .037f, SpatialEnvironment.LivingRoom));
            await check("Equal-rate sentence pauses are isolated across concurrent requests and reuse", () =>
                Verify(modelPath, 24000, .3f, SpatialEnvironment.Echo, speed: 1.5f, checkReuse: true));
            await check("Large sentence pauses preserve the exact signal and duration", () =>
                Verify(modelPath, 24000, 1.1f, SpatialEnvironment.None, checkReuse: true));
        }
        finally { Directory.Delete(directory, true); }
    }

    private static async Task Verify(string modelPath, int sourceRate, float pause, SpatialEnvironment environment,
        float speed = 1f, bool checkReuse = false)
    {
        const string input = "[[a a a a a a a a a a a a a a a a a a a a]]. [[a a a a a a a a a a a a a a a a a a a a]].";
        int processingRate = AudioSampleRate.Resolve(sourceRate, AudioFormat.Opus);
        var config = new PiperConfig
        {
            Audio = { SampleRate = sourceRate },
            PhonemeIdMap = new() { ["_"] = [0], ["^"] = [1], ["$"] = [2], ["a"] = [3], [" "] = [4], ["."] = [5] }
        };
        using var piper = new PiperRunner(modelPath, config,
            new PiperPhonemizer(config, NullLogger<PiperPhonemizer>.Instance),
            new OnnxSettings { Cpu = { IntraOpNumThreads = 1 } }, new HardwareSettings { ForcePiperToCpu = true },
            new ModelSettings(), NullLogger<PiperRunner>.Instance);
        var chunker = new ChunkerSettings { MaxChunkLength = 15, EarlySplit = false, SentencePauseSeconds = pause };
        var punctuation = new DynamicPunctuationMapper(config);
        var textChunker = new TextChunker(chunker, punctuation.Rules, config.PhonemeIdMap);
        // Raw IPA blocks keep this signal check independent of native eSpeak data.
        var espeak = (EspeakWrapper)RuntimeHelpers.GetUninitializedObject(typeof(EspeakWrapper));
        var phonemizer = new UnifiedPhonemizer(espeak, punctuation, config,
            settings: new PhonemizerSettings { UseLanguageDetector = false });
        var chunks = textChunker.Split(input, false).ToArray();
        if (chunks.Length <= 2 || !chunks.Any(c => !c.IsSentenceFinished) || !chunks.Any(c => c.IsSentenceFinished))
            throw new InvalidOperationException("The fixture must contain continuation and sentence boundaries.");

        var context = new SynthesisContext
        {
            Request = new SynthesisRequest { Input = input, Voice = "piper_base", Format = AudioFormat.Pcm,
                Speed = speed, Environment = environment.ToString(),
                EnvironmentIntensity = Intensity, ExtendReverbTail = false },
            PiperConfig = config, PiperRunner = piper, Phonemizer = phonemizer,
            ClonerConfig = new ClonerSettings(), ChunkerConfig = chunker, TextChunker = textChunker,
            DspConfig = new DspSettings { VolumeBoosterDb = 0 },
            EffectsConfig = new EffectsSettings { EnableGlobalEffects = true },
            CanClone = false, OpenVoice = null, AudioProc = null,
            // Capture the same pre-encoder signal an Opus request receives.
            AudioFormat = AudioFormat.Pcm, OutSampleRate = sourceRate, ProcessingSampleRate = processingRate,
            FinalSampleRate = processingRate, EnforceSampleRate = false, DisplaySampleRate = processingRate
        };

        async Task<byte[]> Generate()
        {
            using var output = new MemoryStream();
            await AudioGenerationPipeline.GenerateAsync(context, output, true, default);
            return output.ToArray();
        }

        byte[][] outputs = checkReuse
            ? await Task.WhenAll(Generate(), Generate())
            : [await Generate()];
        if (checkReuse)
        {
            byte[] reused = await Generate();
            if (!outputs[0].AsSpan().SequenceEqual(outputs[1]) || !outputs[0].AsSpan().SequenceEqual(reused))
                throw new InvalidOperationException("Concurrent or repeated generation changed the pause signal.");
        }

        int pauseFrames = (int)(sourceRate * (pause / speed));
        if (checkReuse && sourceRate == processingRate)
        {
            int firstBoundary = Array.FindIndex(chunks, c => c.IsSentenceFinished);
            if (firstBoundary >= chunks.Length - 1)
                throw new InvalidOperationException("The fixture must contain more audio after the first sentence pause.");
            int bytesAfterPause = ((firstBoundary + 1) * FramesPerChunk + pauseFrames) * sizeof(short);

            using var canceled = new CancellationTokenSource();
            using var cancelOutput = new BoundaryOutput(bytesAfterPause, canceled.Cancel);
            try
            {
                await AudioGenerationPipeline.GenerateAsync(context, cancelOutput, true, canceled.Token);
                throw new InvalidOperationException("Cancellation after the first pause was ignored.");
            }
            catch (OperationCanceledException) when (cancelOutput.Reached && canceled.IsCancellationRequested) { }

            using var failedOutput = new BoundaryOutput(bytesAfterPause,
                () => throw new IOException("Injected output failure after the first pause."));
            try
            {
                await AudioGenerationPipeline.GenerateAsync(context, failedOutput, true, default);
                throw new InvalidOperationException("The output failure after the first pause was ignored.");
            }
            catch (IOException) when (failedOutput.Reached) { }

            byte[] recovered = await Generate();
            if (!outputs[0].AsSpan().SequenceEqual(recovered))
                throw new InvalidOperationException("Cancellation or output failure changed a later request.");
        }
        float[] inputPcm = new float[chunks.Length * FramesPerChunk + chunks.Count(c => c.IsSentenceFinished) * pauseFrames];
        int offset = 0;
        foreach (var chunk in chunks)
        {
            inputPcm.AsSpan(offset, FramesPerChunk).Fill(Amplitude);
            offset += FramesPerChunk + (chunk.IsSentenceFinished ? pauseFrames : 0);
        }
        var reference = new AudioResampler(sourceRate, processingRate).Resample(inputPcm);
        try
        {
            var samples = reference.Buffer.AsSpan(0, reference.Length);
            new SpatialEffectsEngine(processingRate).ApplyEnvironment(samples, environment, Intensity);
            VolumeShifter.ApplyVolume(samples, 1f, processingRate);
            using var expected = new MemoryStream();
            using (var manager = new AudioStreamManager(AudioFormat.Pcm, processingRate, expected))
                manager.WriteChunk(samples);
            ComparePcm(expected.ToArray(), outputs[0]);
        }
        finally { ArrayPool<float>.Shared.Return(reference.Buffer); }
    }

    private sealed class BoundaryOutput(int byteCount, Action onBoundary) : MemoryStream
    {
        public bool Reached { get; private set; }

        public override void Flush()
        {
            base.Flush();
            if (Reached || Length < byteCount) return;
            Reached = true;
            onBoundary();
        }
    }

    private static void ComparePcm(byte[] expected, byte[] actual)
    {
        ReadOnlySpan<short> reference = MemoryMarshal.Cast<byte, short>(expected);
        ReadOnlySpan<short> samples = MemoryMarshal.Cast<byte, short>(actual);
        int peakError = 0;
        for (int i = 0; i < Math.Min(reference.Length, samples.Length); i++)
            peakError = Math.Max(peakError, Math.Abs(reference[i] - samples[i]));
        if (Math.Abs(reference.Length - samples.Length) > 1 || peakError > 2)
            throw new InvalidOperationException($"DSP changed at a chunk boundary: {samples.Length}/{reference.Length} frames, peak PCM16 error {peakError}.");
    }
}
