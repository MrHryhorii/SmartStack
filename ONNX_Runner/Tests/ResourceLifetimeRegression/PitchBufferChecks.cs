using System.Buffers;
using System.Runtime.InteropServices;
using ONNX_Runner.Services.Audio;
using ONNX_Runner.Services.Synthesis;

internal static class PitchBufferChecks
{
    internal static void Run(Action<string, Action> check)
    {
        foreach (int rate in new[] { 8000, 16000, 22050, 44100, 48000, 96000, 192000 })
        foreach (float pitch in new[] { .5f, .75f, .95f, 1f, 1.05f, 1.25f, 2f })
        {
            // Include short continuations, long blocks, a boundary/flush, and a second segment
            // on the same processor. At extreme sample rates keep the reference allocation bounded.
            int longLength = rate <= 48000 ? rate + 17 : rate / 3 + 17;
            float[][] chunks = [Signal(1, rate), Signal(17, rate), Signal(longLength, rate),
                Signal(rate / 50, rate), Signal(longLength / 2, rate), Signal(3, rate)];
            check($"Bounded pitch preserves inference-chunk PCM and tails/{rate}/{pitch}", () =>
            {
                using var reference = new PitchShifter(rate);
                using var actual = new PitchShifter(rate);
                reference.SetPitch(pitch);
                actual.SetPitch(pitch);
                for (int pass = 0; pass < 2; pass++)
                {
                    int inputCount = 0, outputCount = 0;
                    foreach (var chunk in chunks)
                    {
                        reference.ProcessChunk(chunk, chunk.Length);
                        float[] expected = new float[chunk.Length + rate];
                        int count = reference.Drain(expected);
                        float[] buffer = ArrayPool<float>.Shared.Rent(1);
                        int length = 0;
                        try
                        {
                            AudioGenerationPipeline.ProcessPitch(actual, chunk, ref buffer, ref length, CancellationToken.None);
                            Require(count == length && Same(expected.AsSpan(0, count), buffer.AsSpan(0, length)),
                                "An inference chunk changed its samples or ready count.");
                            Require(actual.AvailableSamples == 0, "Ready output stayed in the SoundTouch FIFO.");
                            inputCount += chunk.Length;
                            outputCount += length;
                        }
                        finally { ArrayPool<float>.Shared.Return(buffer); }
                    }
                    reference.Flush();
                    actual.Flush();
                    float[] expectedTail = new float[rate];
                    int tail = reference.Drain(expectedTail);
                    float[] tailBuffer = ArrayPool<float>.Shared.Rent(1);
                    int tailLength = 0;
                    try
                    {
                        AudioGenerationPipeline.DrainPitch(actual, ref tailBuffer, ref tailLength);
                        Require(tail == tailLength && Same(expectedTail.AsSpan(0, tail), tailBuffer.AsSpan(0, tailLength)),
                            "Flush changed pitch tail samples.");
                        Require(outputCount + tailLength == inputCount && actual.AvailableSamples == 0,
                            "Pitch processing changed duration or left output pending.");
                    }
                    finally { ArrayPool<float>.Shared.Return(tailBuffer); }
                    reference.Reset();
                    actual.Reset();
                }
            });
        }

        check("Draining a full destination with no ready output does not rent a larger array", () =>
        {
            using var pitch = new PitchShifter(22050);
            float[] buffer = ArrayPool<float>.Shared.Rent(16);
            float[] original = buffer;
            int length = buffer.Length;
            try
            {
                AudioGenerationPipeline.DrainPitch(pitch, ref buffer, ref length);
                Require(ReferenceEquals(original, buffer) && length == original.Length, "Empty drain grew the destination.");
            }
            finally { ArrayPool<float>.Shared.Return(buffer); }
        });

        check("Cancelled pitch processing does not feed samples or replace the destination", () =>
        {
            using var pitch = new PitchShifter(22050);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            float[] buffer = ArrayPool<float>.Shared.Rent(16);
            float[] original = buffer;
            int length = 0;
            try
            {
                bool cancelled = false;
                try
                {
                    AudioGenerationPipeline.ProcessPitch(pitch, Signal(44100, 22050),
                        ref buffer, ref length, cancellation.Token);
                }
                catch (OperationCanceledException) { cancelled = true; }
                Require(cancelled && ReferenceEquals(original, buffer) && length == 0,
                    "Cancellation changed the output destination.");
                pitch.Flush();
                Require(pitch.AvailableSamples == 0, "Cancelled input reached SoundTouch.");
            }
            finally { ArrayPool<float>.Shared.Return(buffer); }
        });

        check("Bounded pitch reduces fresh long-block managed allocation", () =>
        {
            const int rate = 22050;
            float[] source = Signal(2 * rate + 17, rate);
            float[] buffer = ArrayPool<float>.Shared.Rent(source.Length + rate);
            try
            {
                _ = Measure(false);
                _ = Measure(true);
                long whole = Measure(false), bounded = Measure(true);
                Require(whole > 500_000 && bounded < whole / 4,
                    $"Expected much smaller FIFO allocation, got {whole} vs {bounded} bytes.");
            }
            finally { ArrayPool<float>.Shared.Return(buffer); }

            long Measure(bool bounded)
            {
                using var pitch = new PitchShifter(rate);
                pitch.SetPitch(1.25f);
                long before = GC.GetAllocatedBytesForCurrentThread();
                int length = 0;
                if (bounded)
                    AudioGenerationPipeline.ProcessPitch(pitch, source, ref buffer, ref length, CancellationToken.None);
                else
                {
                    pitch.ProcessChunk(source, source.Length);
                    length = pitch.Drain(buffer);
                }
                pitch.Flush();
                AudioGenerationPipeline.DrainPitch(pitch, ref buffer, ref length);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Require(length == source.Length, "Measured output duration changed.");
                return allocated;
            }
        });
    }

    private static float[] Signal(int count, int rate)
    {
        float[] samples = new float[count];
        for (int i = 0; i < count; i++)
        {
            if (i % (rate / 4) < rate / 100) continue;
            double time = i / (double)rate;
            samples[i] = .14f * (float)Math.Sin(2 * Math.PI * (183 * time + 17 * time * time))
                + .05f * (float)Math.Sin(2 * Math.PI * 519 * time);
        }
        return samples;
    }

    private static bool Same(ReadOnlySpan<float> a, ReadOnlySpan<float> b) =>
        MemoryMarshal.AsBytes(a).SequenceEqual(MemoryMarshal.AsBytes(b));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
