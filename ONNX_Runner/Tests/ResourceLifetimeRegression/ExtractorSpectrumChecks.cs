using System.Buffers;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services.Cloning;

internal static class ExtractorSpectrumChecks
{
    public static void Run(Action<string, Action> check)
    {
        foreach ((int fft, int hop) in new[] { (64, 16), (256, 127), (512, 512), (1024, 256), (4096, 1024) })
        {
            var processor = CreateProcessor(fft, hop);
            int pad = (fft - hop) / 2;
            int minimum = Math.Max(pad + 1, fft - 2 * pad);
            int[] lengths = [0, Math.Max(0, pad - 1), pad, pad + 1, minimum - 1,
                minimum, minimum + 1, minimum + 3 * hop + 13, 22050];

            foreach (int length in lengths.Distinct())
            {
                check($"Extractor spectrum preserves shape, bytes and tensor layout ({fft}/{hop}/{length})", () =>
                {
                    float[] input = Samples(length);
                    float[] original = (float[])input.Clone();
                    float[,] expected = processor.GetMagnitudeSpectrogram(input);
                    var actual = processor.GetExtractorSpectrogram(input);
                    try
                    {
                        Require(actual.Frames == expected.GetLength(0) && actual.Bins == expected.GetLength(1),
                            "Extractor spectrum dimensions changed.");
                        if (expected.Length == 0)
                        {
                            Require(actual.Buffer == null, "Empty spectrum should not hold a buffer.");
                            return;
                        }

                        var buffer = actual.Buffer ?? throw new InvalidOperationException("Missing spectrum buffer.");
                        var tensor = OpenVoiceRunner.CreateExtractorInputTensor(buffer, actual.Frames, actual.Bins);
                        Require(tensor.Dimensions.SequenceEqual([1, actual.Frames, actual.Bins]),
                            "ONNX extractor tensor dimensions changed.");
                        Require(tensor.Buffer.Length == expected.Length, "The pooled capacity was exposed as tensor data.");
                        Require(MemoryMarshal.TryGetArray((ReadOnlyMemory<float>)tensor.Buffer, out var segment) &&
                            ReferenceEquals(segment.Array, buffer) && segment.Offset == 0 && segment.Count == expected.Length,
                            "The tensor did not wrap the caller's valid spectrum prefix.");
                        Equal(MemoryMarshal.CreateReadOnlySpan(ref expected[0, 0], expected.Length),
                            tensor.Buffer.Span, "Extractor spectrum values changed.");
                    }
                    finally
                    {
                        if (actual.Buffer != null) ArrayPool<float>.Shared.Return(actual.Buffer);
                        Equal(input, original, "The source PCM was modified.");
                    }
                });
            }
        }

        check("Extractor tensor wraps oversized storage without copying or exposing stale pooled samples", () =>
        {
            float[] input = new float[31];
            for (int i = 0; i < input.Length; i++) input[i] = i < 15 ? i + .25f : float.NaN;
            var tensor = OpenVoiceRunner.CreateExtractorInputTensor(input, 3, 5);
            Require(tensor.Buffer.Length == 15, "Tensor exposed its unused capacity.");
            input[7] = -3.125f;
            Require(tensor.Buffer.Span[7] == -3.125f, "Tensor did not reference the original storage.");
            Require(tensor.Dimensions.SequenceEqual([1, 3, 5]), "ONNX layout changed.");
            Require(input.AsSpan(15).ToArray().All(float.IsNaN), "Unused capacity was modified.");
        });

        check("Extractor tensor rejects invalid dimensions, overflow and insufficient capacity", () =>
        {
            Expect<ArgumentException>(() => OpenVoiceRunner.CreateExtractorInputTensor(null, 0, 0));
            Expect<ArgumentException>(() => OpenVoiceRunner.CreateExtractorInputTensor(new float[1], -1, 1));
            Expect<ArgumentNullException>(() => OpenVoiceRunner.CreateExtractorInputTensor(null, 1, 1));
            Expect<OverflowException>(() => OpenVoiceRunner.CreateExtractorInputTensor(new float[1], int.MaxValue, 2));
            Expect<ArgumentOutOfRangeException>(() => OpenVoiceRunner.CreateExtractorInputTensor(new float[7], 2, 4));
        });

        check("Extractor preparation transfers exactly one lease and returns padded scratch", () =>
        {
            var processor = CreateProcessor(1024, 256);
            float[] input = Samples(22050);
            using var observer = new PoolEvents();
            observer.Begin();
            try
            {
                var actual = processor.GetExtractorSpectrogram(input);
                var buffer = actual.Buffer ?? throw new InvalidOperationException("Missing spectrum.");
                try
                {
                    Require(observer.RentCount == 2 && observer.Outstanding == 1,
                        "Expected the spectrum lease and returned padded scratch.");
                    Require(!observer.WasReturned(buffer), "Returned spectrum before the caller consumed it.");
                    _ = OpenVoiceRunner.CreateExtractorInputTensor(buffer, actual.Frames, actual.Bins);
                    Require(observer.Outstanding == 1 && observer.RentCount == 2,
                        "Tensor construction rented or returned the spectrum.");
                }
                finally { ArrayPool<float>.Shared.Return(buffer); }
                Require(observer.Outstanding == 0, "Caller did not release its spectrum lease.");
            }
            finally { observer.End(); }
        });

        check("Empty or incomplete spectra retain no pool lease", () =>
        {
            var processor = CreateProcessor(512, 512);
            using var observer = new PoolEvents();
            observer.Begin();
            try
            {
                foreach (int length in new[] { 0, 1, 511 })
                {
                    var result = processor.GetExtractorSpectrogram(new float[length]);
                    Require(result.Buffer == null && result.Frames == 0 && result.Bins == 0,
                        "Incomplete reference returned a tensor.");
                    Require(observer.Outstanding == 0, "Incomplete reference left rented scratch.");
                }
            }
            finally { observer.End(); }
        });

        check("Extractor returns spectrum and padded PCM leases on a managed FFT preparation failure", () =>
        {
            var processor = CreateProcessor(1024, 256);
            // Inject a truncated window so the actual frame-fill operation fails after both rents.
            typeof(AudioProcessor).GetField("_hanningWindow", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(processor, new float[1]);
            float[] input = Samples(4096);
            using var observer = new PoolEvents();
            observer.Begin();
            try
            {
                Expect<ArgumentOutOfRangeException>(() =>
                {
                    var result = processor.GetExtractorSpectrogram(input);
                    if (result.Buffer != null) ArrayPool<float>.Shared.Return(result.Buffer);
                });
                Require(observer.RentCount == 2 && observer.Outstanding == 0,
                    "A failed frame fill did not return both leases.");
            }
            finally { observer.End(); }
        });

        check("Unloaded extractor does not take ownership of caller storage", () =>
        {
            // No ONNX session is created: directly exercise the existing unloaded-session guard.
            var runner = (OpenVoiceRunner)RuntimeHelpers.GetUninitializedObject(typeof(OpenVoiceRunner));
            using var observer = new PoolEvents();
            observer.Begin();
            try
            {
                float[] input = ArrayPool<float>.Shared.Rent(15);
                try
                {
                    Expect<InvalidOperationException>(() => runner.ExtractToneColor(input, 3, 5));
                    Require(observer.Outstanding == 1 && !observer.WasReturned(input),
                        "Failed extraction unexpectedly returned caller storage.");
                }
                finally { ArrayPool<float>.Shared.Return(input); }
                Require(observer.Outstanding == 0, "Caller did not release the failed extraction input.");
            }
            finally { observer.End(); }
        });

        check("Parallel extractor spectra retain distinct input and output storage", () =>
        {
            var processor = CreateProcessor(1024, 256);
            Parallel.For(0, 16, i =>
            {
                float[] input = Samples(2223 + i * 31);
                input.AsSpan().Fill(.02f * (i + 1));
                float[,] expected = processor.GetMagnitudeSpectrogram(input);
                var result = processor.GetExtractorSpectrogram(input);
                var buffer = result.Buffer ?? throw new InvalidOperationException("Missing spectrum.");
                try
                {
                    Require(result.Frames == expected.GetLength(0) && result.Bins == expected.GetLength(1),
                        "Parallel shape mismatch.");
                    Equal(MemoryMarshal.CreateReadOnlySpan(ref expected[0, 0], expected.Length),
                        buffer.AsSpan(0, expected.Length), "Parallel extraction shared mutable storage.");
                }
                finally { ArrayPool<float>.Shared.Return(buffer); }
            });
        });
    }

    private static AudioProcessor CreateProcessor(int fft, int hop) =>
        new(new ToneConfig { Data = new ToneDataConfig { FilterLength = fft, HopLength = hop, SamplingRate = 22050 } });

    private static float[] Samples(int length)
    {
        var input = new float[length];
        var random = new Random(length);
        for (int i = 0; i < input.Length; i++)
            input[i] = i % 17 == 0 ? 0f : .3f * (float)(random.NextDouble() * 2 - 1);
        return input;
    }

    private static void Equal(ReadOnlySpan<float> expected, ReadOnlySpan<float> actual, string message) =>
        Require(MemoryMarshal.Cast<float, int>(expected).SequenceEqual(MemoryMarshal.Cast<float, int>(actual)), message);

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
