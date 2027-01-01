using System.Buffers;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NAudio.Wave;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services.Audio;
using ONNX_Runner.Services.Cloning;
using ONNX_Runner.Services.Inference;

internal static class BaseReferenceChecks
{
    public static void Run(Action<string, Action> check)
    {
        int vector = Vector<float>.Count;
        int block = vector * 128;
        foreach (int length in new[] { 0, 1, vector - 1, vector, vector + 1,
                     block - 1, block, block + 1, 2 * block + vector - 1, 22050 })
        {
            check($"Piper WAV bytes and direct PCM16 roundtrip agree ({length})", () =>
            {
                float[] input = Samples(length);
                byte[] expected = HistoricalWav(input, 22050);
                var runner = CreateWavOnlyRunner(22050);
                Require(runner.SampleRate == 22050, "Reference rate must come from the Piper runner.");
                Require(expected.AsSpan().SequenceEqual(runner.ConvertToWav(input)),
                    "The public Piper WAV output changed.");

                float[] direct = new float[length + 9];
                direct.AsSpan().Fill(.717f);
                input.CopyTo(direct, 3);
                PiperRunner.QuantizeReferencePcm(direct.AsSpan(3, length));
                if (length > 0)
                    Equal(Decode(expected), direct.AsSpan(3, length), "Direct PCM differs from the historical WAV decode.");
                Require(direct.AsSpan(0, 3).ToArray().All(x => x == .717f) &&
                    direct.AsSpan(3 + length).ToArray().All(x => x == .717f),
                    "Quantization modified samples outside the valid region.");
            });
        }

        check("Direct reference SIMD conversion is exact across PCM16 steps and arbitrary float bits", () =>
        {
            int count = 65535 * 3 + 17;
            var input = new float[count];
            for (int i = -32767; i <= 32767; i++)
            {
                float step = i / 32767f;
                int offset = (i + 32767) * 3;
                input[offset] = MathF.BitDecrement(step);
                input[offset + 1] = step;
                input[offset + 2] = MathF.BitIncrement(step);
            }
            var random = new Random(20871);
            for (int i = count - 17; i < count; i++)
                input[i] = BitConverter.Int32BitsToSingle((int)random.NextInt64(int.MinValue, (long)int.MaxValue + 1));
            float[] expected = Decode(HistoricalWav(input, 22050));
            PiperRunner.QuantizeReferencePcm(input);
            Equal(expected, input, "Vectorized quantization differs at PCM16 steps.");
        });

        // The actual normalized time-domain data and extractor tensor must remain identical.
        foreach ((int sourceRate, int targetRate) in new[] { (22050, 22050), (16000, 22050),
                     (44100, 22050), (48000, 24000), (24000, 48000) })
        {
            foreach (int length in new[] { block + 1, sourceRate, sourceRate * 9 + 17 })
            {
                check($"Base reference PCM, LUFS and spectrum match previous path ({sourceRate}/{targetRate}/{length})", () =>
                {
                    float[] input = Samples(length);
                    var expected = HistoricalPrepare(input, sourceRate, targetRate);
                    var actual = BaseVoiceGenerator.PrepareReferenceAudio(RentInput(input), sourceRate, targetRate);
                    try
                    {
                        Require(actual.Length == expected.Length, "Reference PCM duration changed.");
                        Span<float> oldPcm = expected.Buffer.AsSpan(0, expected.Length);
                        Span<float> newPcm = actual.Buffer.AsSpan(0, actual.Length);
                        Equal(oldPcm, newPcm, "Reference PCM changed.");
                        var processor = new AudioProcessor(new ToneConfig
                        {
                            Data = new ToneDataConfig { FilterLength = 1024, HopLength = 256, SamplingRate = targetRate }
                        });
                        processor.NormalizeLufs(oldPcm, targetRate, -23);
                        processor.NormalizeLufs(newPcm, targetRate, -23);
                        Equal(oldPcm, newPcm, "Normalized reference PCM changed.");
                        float[,] oldSpec = processor.GetMagnitudeSpectrogram(oldPcm);
                        float[,] newSpec = processor.GetMagnitudeSpectrogram(newPcm);
                        Require(oldSpec.GetLength(0) == newSpec.GetLength(0) &&
                            oldSpec.GetLength(1) == newSpec.GetLength(1), "Extractor input shape changed.");
                        if (oldSpec.Length > 0)
                            Equal(MemoryMarshal.CreateReadOnlySpan(ref oldSpec[0, 0], oldSpec.Length),
                                MemoryMarshal.CreateReadOnlySpan(ref newSpec[0, 0], newSpec.Length),
                                "Extractor input magnitude changed.");
                    }
                    finally
                    {
                        ArrayPool<float>.Shared.Return(expected.Buffer);
                        ArrayPool<float>.Shared.Return(actual.Buffer);
                    }
                });
            }

            check($"Base reference transfers a single owned lease ({sourceRate}/{targetRate})", () =>
            {
                float[] input = Samples(22050);
                using var observer = new PoolEvents();
                observer.Begin();
                try
                {
                    var raw = RentInput(input);
                    var actual = BaseVoiceGenerator.PrepareReferenceAudio(raw, sourceRate, targetRate);
                    try
                    {
                        bool sameRate = sourceRate == targetRate;
                        Require(ReferenceEquals(raw.Buffer, actual.Buffer) == sameRate,
                            "Equal-rate reference must retain the original pool lease.");
                        Require(observer.WasReturned(raw.Buffer) != sameRate &&
                            !observer.WasReturned(actual.Buffer), "Input/output pool ownership is incorrect.");
                        Require(observer.Outstanding == 1, "More than one reference lease is outstanding.");
                        if (sameRate) Require(observer.RentCount == 1, "Equal-rate preparation rented a second array.");
                    }
                    finally { ArrayPool<float>.Shared.Return(actual.Buffer); }
                    Require(observer.Outstanding == 0, "Caller did not release the reference lease.");
                }
                finally { observer.End(); }
            });
        }

        foreach ((int length, int sourceRate, int targetRate) in new[] { (0, 22050, 22050),
                     (1, 0, 22050), (1, 22050, 0), (int.MaxValue, 22050, 22050) })
        {
            check($"Invalid reference returns its input lease ({length}/{sourceRate}/{targetRate})", () =>
            {
                using var observer = new PoolEvents();
                observer.Begin();
                try
                {
                    float[] raw = ArrayPool<float>.Shared.Rent(1);
                    try
                    {
                        var unexpected = BaseVoiceGenerator.PrepareReferenceAudio((raw, length), sourceRate, targetRate);
                        ArrayPool<float>.Shared.Return(unexpected.Buffer);
                        throw new InvalidOperationException("An invalid reference was accepted.");
                    }
                    catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException) { }
                    Require(observer.WasReturned(raw) && observer.Outstanding == 0,
                        "Invalid reference left a pooled input outstanding.");
                }
                finally { observer.End(); }
            });
        }

        check("Distinct base references prepare independently in parallel", () =>
        {
            Parallel.For(0, 16, i =>
            {
                float[] input = Samples(1025 + i);
                input[0] = i * .041f;
                int rate = i % 2 == 0 ? 22050 : 16000;
                var expected = HistoricalPrepare(input, rate, 22050);
                var actual = BaseVoiceGenerator.PrepareReferenceAudio(RentInput(input), rate, 22050);
                try { Equal(expected.Buffer.AsSpan(0, expected.Length), actual.Buffer.AsSpan(0, actual.Length),
                    "Parallel reference preparation changed PCM."); }
                finally
                {
                    ArrayPool<float>.Shared.Return(expected.Buffer);
                    ArrayPool<float>.Shared.Return(actual.Buffer);
                }
            });
        });
    }

    // Only the managed WAV writer is exercised; no constructor, native ONNX session, or inference.
    internal static PiperRunner CreateWavOnlyRunner(int rate)
    {
        var runner = (PiperRunner)RuntimeHelpers.GetUninitializedObject(typeof(PiperRunner));
        typeof(PiperRunner).GetField("_config", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(runner, new PiperConfig { Audio = new AudioConfig { SampleRate = rate } });
        return runner;
    }

    internal static (float[] Buffer, int Length) RentInput(ReadOnlySpan<float> input)
    {
        float[] buffer = ArrayPool<float>.Shared.Rent(input.Length);
        input.CopyTo(buffer);
        return (buffer, input.Length);
    }

    internal static (float[] Buffer, int Length) HistoricalPrepare(
        ReadOnlySpan<float> input, int sourceRate, int targetRate) =>
        new AudioResampler(sourceRate, targetRate).Resample(Decode(HistoricalWav(input, sourceRate)));

    private static float[] Decode(byte[] wav)
    {
        using var stream = new MemoryStream(wav);
        using var reader = new WaveFileReader(stream);
        var provider = reader.ToSampleProvider();
        var samples = new float[checked((int)(reader.Length / sizeof(short)))];
        int read = 0;
        while (read < samples.Length)
        {
            int count = provider.Read(samples.AsSpan(read));
            if (count <= 0) break;
            read += count;
        }
        Require(read == samples.Length, "Historical WAV decode did not read the complete reference.");
        return samples;
    }

    internal static float[] Samples(int length)
    {
        var random = new Random(length);
        float[] input = new float[length];
        float[] boundaries = [-0f, 0, float.Epsilon, -float.Epsilon, 1, -1, 1.2f, -1.2f,
            float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1f / 32767, -1f / 32767,
            MathF.BitDecrement(1), MathF.BitIncrement(-1)];
        for (int i = 0; i < length; i++)
            input[i] = i % 31 < boundaries.Length ? boundaries[i % 31] : (float)(random.NextDouble() * 2 - 1);
        return input;
    }

    private static void Equal(ReadOnlySpan<float> expected, ReadOnlySpan<float> actual, string message) =>
        Require(MemoryMarshal.Cast<float, int>(expected).SequenceEqual(MemoryMarshal.Cast<float, int>(actual)), message);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    // The pre-change WAV writer is retained as a separate quantization oracle.
    internal static byte[] HistoricalWav(ReadOnlySpan<float> audioSamples, int sampleRate)
    {
        using var memoryStream = new MemoryStream();
        var waveFormat = new WaveFormat(sampleRate, 16, 1);

        using (var writer = new WaveFileWriter(memoryStream, waveFormat))
        {
            // 16-bit audio requires 2 bytes per sample.
            int requiredBytes = audioSamples.Length * 2;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(requiredBytes);

            try
            {
                // --- HARDWARE ACCELERATION (SIMD) ---
                // Process 4 or 8 samples in a single CPU operation.
                int vectorSize = Vector<float>.Count;
                int i = 0;

                var minVec = new Vector<float>(-1f);
                var maxVec = new Vector<float>(1f);
                var multVec = new Vector<float>(32767f); // Multiplier for 16-bit range

                for (; i <= audioSamples.Length - vectorSize; i += vectorSize)
                {
                    var vSamples = new Vector<float>(audioSamples[i..]);

                    // Clamp values to [-1, 1] to prevent "clipping" artifacts (loud popping sounds)
                    var vClamped = Vector.Max(minVec, Vector.Min(maxVec, vSamples));
                    var vScaled = vClamped * multVec;

                    for (int k = 0; k < vectorSize; k++)
                    {
                        short shortSample = (short)vScaled[k];
                        int bufferIndex = (i + k) * 2;
                        // Manual byte-packing (Little Endian)
                        buffer[bufferIndex] = (byte)(shortSample & 0xFF);
                        buffer[bufferIndex + 1] = (byte)((shortSample >> 8) & 0xFF);
                    }
                }

                // Process the remaining samples (the "tail") that didn't fit into a SIMD vector.
                for (; i < audioSamples.Length; i++)
                {
                    float sample = Math.Clamp(audioSamples[i], -1f, 1f) * 32767f;
                    short shortSample = (short)sample;
                    buffer[i * 2] = (byte)(shortSample & 0xFF);
                    buffer[i * 2 + 1] = (byte)((shortSample >> 8) & 0xFF);
                }

                writer.Write(buffer, 0, requiredBytes);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        return memoryStream.ToArray();
    }
}
