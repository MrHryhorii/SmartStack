using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using NAudio.Wave;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Services.Audio.Encoding;

internal static class PcmConversionChecks
{
    internal static void Run(Action<string, Action> check)
    {
        int width = Vector<float>.Count;
        int[] lengths = [0, 1, width - 1, width, width + 1, 2 * width - 1,
            2 * width, 2 * width + 1, 3 * width, 4 * width + 3, 220, 480, 22051];
        foreach (int length in lengths)
        foreach (int kind in new[] { 0, 1, 2, 3 })
        {
            check($"PCM16 conversion remains exact at length {length}, signal {kind}", () =>
            {
                float[] input = CreateSignal(length, kind);
                foreach (AudioFormat format in new[] { AudioFormat.Pcm, AudioFormat.Wav })
                {
                    Verify(input, length + 1, format);
                    Verify(input, 2 * width + 1, format);
                }
            });
        }

        check("Concurrent PCM16 conversion preserves independent output", () =>
        {
            Parallel.For(0, 8, i =>
                Verify(CreateSignal(22051 + i, i % 4), 480 + i, i % 2 == 0 ? AudioFormat.Pcm : AudioFormat.Wav));
        });
    }

    internal static void RunWriterOwnership(Action<string, Action> check)
    {
        foreach (AudioFormat format in new[] { AudioFormat.Pcm, AudioFormat.Wav })
        foreach (int length in new[] { 1, 17, 220, 4097, 65537 })
        {
            check($"{format} uses one temporary writer rental for {length} samples", () =>
                VerifyWriterOwnership(format, length, fail: false));
            check($"{format} returns its single writer rental on failure for {length} samples", () =>
                VerifyWriterOwnership(format, length, fail: true));
        }
    }

    private static void VerifyWriterOwnership(AudioFormat format, int length, bool fail)
    {
        using var target = new FailingSink(checked(length * 4 + 1024));
        using var encoder = new AudioStreamManager(format, 22050, target);
        float[] input = CreateSignal(length, 1);
        encoder.WriteChunk(input);
        long before = encoder.SamplesWritten;
        target.Fail = fail;
        using var events = new PoolEvents();
        bool failed = false;
        events.Begin();
        try
        {
            encoder.WriteChunk(Span<float>.Empty);
            encoder.WriteChunk(input);
        }
        catch (IOException) when (fail)
        {
            failed = true;
        }
        finally
        {
            events.End();
            if (fail) encoder.Abort();
        }

        if (failed != fail || events.RentCount != 1 || events.Outstanding != 0)
            throw new InvalidOperationException($"Unexpected writer leases: {events.RentCount} rents, {events.Outstanding} outstanding.");
        if (encoder.SamplesWritten != before + (fail ? 0 : length))
            throw new InvalidOperationException("A failed write changed the accepted sample count.");
    }

    private sealed class FailingSink(int capacity) : MemoryStream(capacity)
    {
        internal bool Fail { get; set; }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Fail) throw new IOException("Injected PCM writer fault.");
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (Fail) throw new IOException("Injected PCM writer fault.");
            base.Write(buffer);
        }
    }

    private static float[] CreateSignal(int length, int kind)
    {
        float[] values = new float[length];
        var rng = new Random(701 + length + kind);
        float[] unusual = [0f, -0f, 1f, -1f, 2f, -2f, float.MaxValue, float.MinValue,
            float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.Epsilon, -float.Epsilon];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = kind switch
            {
                0 => (float)(0.8 * Math.Sin(i * 0.17)),
                1 => (float)(rng.NextDouble() * 4.0 - 2.0),
                2 => unusual[i % unusual.Length],
                _ => BitConverter.Int32BitsToSingle(rng.Next(int.MinValue, int.MaxValue))
            };
        }
        return values;
    }

    private static void Verify(float[] input, int blockLength, AudioFormat format)
    {
        using var target = new MemoryStream();
        using var encoder = new AudioStreamManager(format, 22050, target);
        byte[] original = MemoryMarshal.AsBytes(input.AsSpan()).ToArray();
        byte[] expected = new byte[input.Length * sizeof(short)];
        for (int offset = 0; offset < input.Length; offset += blockLength)
        {
            int count = Math.Min(blockLength, input.Length - offset);
            var samples = input.AsSpan(offset, count);
            ConvertReference(samples, expected.AsSpan(offset * sizeof(short), count * sizeof(short)));
            encoder.WriteChunk(samples);
        }
        encoder.Dispose();
        if (format == AudioFormat.Wav)
        {
            using var reference = new MemoryStream();
            using (var writer = new WaveFileWriter(reference, new WaveFormat(22050, 16, 1)))
                writer.Write(expected, 0, expected.Length);
            expected = reference.ToArray();
        }
        if (encoder.SamplesWritten != input.Length || !target.ToArray().AsSpan().SequenceEqual(expected) ||
            !MemoryMarshal.AsBytes(input.AsSpan()).SequenceEqual(original))
            throw new InvalidOperationException("PCM16 bytes, source samples or sample count changed.");
    }

    // The historical SIMD clamp followed by scalar truncation is the compatibility oracle.
    private static void ConvertReference(ReadOnlySpan<float> samples, Span<byte> bytes)
    {
        int width = Vector<float>.Count;
        int i = 0;
        for (; i <= samples.Length - width; i += width)
        {
            var scaled = Vector.Max(new Vector<float>(-1f),
                Vector.Min(new Vector<float>(1f), new Vector<float>(samples[i..]))) * new Vector<float>(32767f);
            for (int lane = 0; lane < width; lane++)
                BinaryPrimitives.WriteInt16LittleEndian(bytes[((i + lane) * sizeof(short))..], (short)scaled[lane]);
        }
        for (; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes[(i * sizeof(short))..],
                (short)(Math.Clamp(samples[i], -1f, 1f) * 32767f));
    }
}
