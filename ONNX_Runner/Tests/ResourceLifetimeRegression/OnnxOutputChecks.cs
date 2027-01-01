using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime.Tensors;

internal static class OnnxOutputChecks
{
    public static void Run(Action<string, Action> check, Func<Tensor<float>, (float[] Buffer, int Length)> copy)
    {
        foreach (int length in new[] { 0, 1, 17, 1025, 22050 })
        {
            check($"Piper dense output preserves the exact valid PCM prefix ({length})", () =>
            {
                float[] backing = new float[length + 11];
                float[] expected = Samples(length);
                expected.CopyTo(backing, 5);
                var tensor = new DenseTensor<float>(backing.AsMemory(5, length), [1, 1, length]);
                Verify(copy, tensor, expected, backing);
            });

            check($"Piper non-dense output preserves the exact valid PCM prefix ({length})", () =>
            {
                float[] expected = Samples(length);
                Verify(copy, new TestTensor(expected), expected, expected);
            });
        }

        foreach (int failAt in new[] { 0, 8, 16 })
        {
            check($"Piper returns the output lease when reading non-dense sample {failAt} fails", () =>
            {
                var tensor = new TestTensor(Samples(17), failAt);
                VerifyFailure(copy, tensor, tensor.Fault);
            });
        }

        check("Piper returns the output lease when reading dense tensor memory fails", () =>
        {
            using var memory = new FailingMemory();
            var tensor = new DenseTensor<float>(memory.Region(17), [1, 1, 17]);
            VerifyFailure(copy, tensor, memory.Fault);
        });

        check("Piper successful copies transfer exactly one lease to the caller", () =>
        {
            float[] expected = Samples(1025);
            foreach (Tensor<float> tensor in new Tensor<float>[]
                     { new DenseTensor<float>(expected, [1, 1, expected.Length]), new TestTensor(expected) })
            {
                using var observer = new PoolEvents();
                observer.Begin();
                try
                {
                    var result = copy(tensor);
                    try
                    {
                        Require(observer.RentCount == 1 && observer.Outstanding == 1,
                            "The completed output must remain rented until the caller returns it.");
                        Require(!observer.WasReturned(result.Buffer), "The output was returned before the caller consumed it.");
                        Require(result.Length == expected.Length, "The returned audio length changed.");
                    }
                    finally { ArrayPool<float>.Shared.Return(result.Buffer); }
                    Require(observer.Outstanding == 0, "The caller's return did not release the output lease.");
                }
                finally { observer.End(); }
            }
        });

        check("Piper output copies remain isolated across parallel requests", () =>
        {
            Parallel.For(0, 16, i =>
            {
                float[] expected = Samples(129 + i);
                expected[0] = i * .125f;
                Tensor<float> tensor = i % 2 == 0
                    ? new DenseTensor<float>(expected, [1, 1, expected.Length])
                    : new TestTensor(expected);
                Verify(copy, tensor, expected, expected);
            });
        });
    }

    private static void VerifyFailure(Func<Tensor<float>, (float[] Buffer, int Length)> copy,
        Tensor<float> tensor, InvalidOperationException fault)
    {
        using var observer = new PoolEvents();
        InvalidOperationException? error = null;
        observer.Begin();
        try
        {
            var unexpected = copy(tensor);
            ArrayPool<float>.Shared.Return(unexpected.Buffer);
            throw new Exception("The faulting tensor unexpectedly completed.");
        }
        catch (InvalidOperationException ex) when (ReferenceEquals(ex, fault))
        {
            error = ex;
        }
        finally { observer.End(); }

        Require(ReferenceEquals(error, fault), "The original copy error was not preserved.");
        Require(observer.RentCount == 1, "The test did not observe the output buffer rental.");
        Require(observer.Outstanding == 0, "The failed output copy left a pooled buffer outstanding.");
    }

    private static void Verify(Func<Tensor<float>, (float[] Buffer, int Length)> copy,
        Tensor<float> tensor, float[] expected, float[] backing)
    {
        float[] original = (float[])backing.Clone();
        var result = copy(tensor);
        try
        {
            Require(result.Length == expected.Length && result.Buffer.Length >= result.Length,
                "The returned length does not match the valid tensor data.");
            Require(!ReferenceEquals(result.Buffer, backing), "The output aliases caller-owned tensor memory.");
            Require(MemoryMarshal.Cast<float, int>(result.Buffer.AsSpan(0, result.Length))
                .SequenceEqual(MemoryMarshal.Cast<float, int>(expected.AsSpan())), "The PCM samples changed.");
            Require(MemoryMarshal.Cast<float, int>(backing.AsSpan())
                .SequenceEqual(MemoryMarshal.Cast<float, int>(original.AsSpan())), "The input tensor memory changed.");
        }
        finally { ArrayPool<float>.Shared.Return(result.Buffer); }
    }

    private static float[] Samples(int length)
    {
        var result = new float[length];
        for (int i = 0; i < length; i++)
            result[i] = (i % 5) switch
            {
                0 => -0f,
                1 => BitConverter.Int32BitsToSingle(unchecked((int)0x7FC12345)),
                2 => float.Epsilon,
                _ => .4f * MathF.Sin(i * .127f)
            };
        return result;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class FailingMemory : MemoryManager<float>
    {
        public InvalidOperationException Fault { get; } = new("Injected dense tensor memory failure.");

        public Memory<float> Region(int length) => CreateMemory(length);

        public override Span<float> GetSpan() => throw Fault;

        public override MemoryHandle Pin(int elementIndex = 0) =>
            throw new NotSupportedException("The managed copy does not pin memory.");

        public override void Unpin() { }

        protected override void Dispose(bool disposing) { }
    }

    private sealed class TestTensor(float[] samples, int failAt = -1) : Tensor<float>(samples.Length)
    {
        public InvalidOperationException Fault { get; } = new("Injected output tensor read failure.");

        public override float GetValue(int index) =>
            index == failAt ? throw Fault : samples[index];

        public override void SetValue(int index, float value) => samples[index] = value;

        public override Tensor<float> Clone() => new TestTensor((float[])samples.Clone(), failAt);

        public override Tensor<TResult> CloneEmpty<TResult>(ReadOnlySpan<int> dimensions) =>
            new DenseTensor<TResult>(dimensions);

        public override Tensor<float> Reshape(ReadOnlySpan<int> dimensions) =>
            throw new NotSupportedException("Reshape is not needed by the output copy.");
    }
}
