using System.Buffers.Binary;
using System.Numerics;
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
                Verify(input, length + 1);
                Verify(input, 2 * width + 1);
            });
        }

        check("Concurrent PCM16 conversion preserves independent output", () =>
        {
            Parallel.For(0, 8, i => Verify(CreateSignal(22051 + i, i % 4), 480 + i));
        });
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

    private static void Verify(float[] input, int blockLength)
    {
        using var target = new MemoryStream();
        using var encoder = new AudioStreamManager(AudioFormat.Pcm, 22050, target);
        byte[] expected = new byte[input.Length * sizeof(short)];
        for (int offset = 0; offset < input.Length; offset += blockLength)
        {
            int count = Math.Min(blockLength, input.Length - offset);
            var samples = input.AsSpan(offset, count);
            ConvertReference(samples, expected.AsSpan(offset * sizeof(short), count * sizeof(short)));
            encoder.WriteChunk(samples);
        }
        if (encoder.SamplesWritten != input.Length || !target.ToArray().AsSpan().SequenceEqual(expected))
            throw new InvalidOperationException("PCM16 bytes or sample count changed.");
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
