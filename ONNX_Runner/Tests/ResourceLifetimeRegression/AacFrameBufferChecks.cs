using System.Reflection;
using ONNX_Runner.Services.Audio.Encoding;

internal static class AacFrameBufferChecks
{
    private const int MaxAdtsFrameBytes = 0x1FFF;
    private const int FrameSamples = 1024;
    private static readonly int[] SampleRates =
        [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000];
    private static readonly Type EncoderType = typeof(AudioStreamManager).Assembly
        .GetType("ONNX_Runner.Services.Audio.Encoding.AacStreamEncoder")!;
    private static readonly FieldInfo OutputBuffer = EncoderType.GetField("_outputBuffer", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private delegate void WriteSamples(ReadOnlySpan<float> samples);

    public static void Run(Action<string, Action> check)
    {
        check("AAC output lease is bounded by the ADTS frame length field", () =>
        {
            using var target = new MemoryStream();
            using var events = new PoolEvents();
            events.Begin();
            using var encoder = CreateEncoder(target, 24000, 96);
            byte[] buffer = (byte[])OutputBuffer.GetValue(encoder)!;
            encoder.Dispose();
            events.End();
            Require(buffer.Length >= MaxAdtsFrameBytes && buffer.Length <= 8192,
                $"Unexpected AAC output buffer capacity: {buffer.Length} bytes.");
            Require(events.WasReturned(buffer) && events.Outstanding == 0 && target.CanWrite,
                "An AAC encoder lease was retained or the transport was closed.");
        });

        foreach (int rate in SampleRates)
        {
            check($"AAC frame sizes, overlap and final padding remain valid at {rate} Hz", () =>
            {
                float[] samples = new float[3 * FrameSamples + 17];
                var random = new Random(rate);
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = (i / FrameSamples) switch
                    {
                        0 => 0f,
                        1 => i % 2 == 0 ? 1f : -1f,
                        2 => (float)(random.NextDouble() * 2 - 1),
                        _ => .25f
                    };

                foreach (int bitrate in new[] { 16, 96, 320 })
                {
                    byte[] complete = Encode(rate, bitrate, samples, samples.Length);
                    byte[] fragmented = Encode(rate, bitrate, samples, 317);
                    Require(complete.AsSpan().SequenceEqual(fragmented), "AAC input partitioning changed its bytes.");
                    Require(CountFrames(complete, Array.IndexOf(SampleRates, rate)) == 5,
                        "AAC overlap or final frame count changed.");
                }
            });

            check($"AAC spectral writer fits the ADTS bound at {rate} Hz", () =>
                VerifySpectralWriter(rate));
        }

        foreach (bool finalize in new[] { false, true })
        {
            check($"AAC {(finalize ? "final" : "full")} frame failure returns every lease", () =>
            {
                using var target = new TestStream(0);
                using var events = new PoolEvents();
                events.Begin();
                using var encoder = CreateEncoder(target, 24000, 96);
                var write = EncoderType.GetMethod("WriteSamples")!.CreateDelegate<WriteSamples>(encoder);
                var abort = EncoderType.GetMethod("Abort")!.CreateDelegate<Action>(encoder);
                byte[] buffer = (byte[])OutputBuffer.GetValue(encoder)!;
                bool failed = false;
                try
                {
                    write(new float[finalize ? 1 : FrameSamples]);
                    if (finalize) encoder.Dispose();
                }
                catch (IOException) { failed = true; }
                finally { abort(); encoder.Dispose(); events.End(); }
                Require(failed && events.WasReturned(buffer) && events.Outstanding == 0 && !target.Closed,
                    "Failed AAC frame retained a lease or closed its transport.");
            });
        }
        check("Independent AAC streams use separate output leases", () =>
        {
            float[] samples = new float[2 * FrameSamples + 1];
            Parallel.For(0, 8, i =>
            {
                int rate = SampleRates[i];
                using var firstTarget = new MemoryStream();
                using var secondTarget = new MemoryStream();
                using var first = CreateEncoder(firstTarget, rate, 96);
                using var second = CreateEncoder(secondTarget, rate, 96);
                Require(!ReferenceEquals(OutputBuffer.GetValue(first), OutputBuffer.GetValue(second)),
                    "Independent AAC encoders share a live output buffer.");
                var firstWrite = EncoderType.GetMethod("WriteSamples")!.CreateDelegate<WriteSamples>(first);
                var secondWrite = EncoderType.GetMethod("WriteSamples")!.CreateDelegate<WriteSamples>(second);
                for (int offset = 0; offset < samples.Length; offset += 19)
                    firstWrite(samples.AsSpan(offset, Math.Min(19, samples.Length - offset)));
                secondWrite(samples);
                first.Dispose();
                second.Dispose();
                Require(firstTarget.ToArray().AsSpan().SequenceEqual(secondTarget.ToArray()),
                    "Concurrent AAC output changed.");
            });
        });
    }

    private static void VerifySpectralWriter(int rate)
    {
        using var target = new MemoryStream();
        using var encoder = CreateEncoder(target, rate, 320);
        var quantized = (short[])EncoderType.GetField("_quantized", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(encoder)!;
        byte[] output = (byte[])OutputBuffer.GetValue(encoder)!;
        var writerType = EncoderType.GetNestedType("AacBitWriter", BindingFlags.NonPublic)!;
        var buildBands = EncoderType.GetMethod("BuildBandCodebooks", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var count = EncoderType.GetMethod("CountRawDataBits", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var write = EncoderType.GetMethod("WriteRawDataBlock", BindingFlags.Instance | BindingFlags.NonPublic)!;

        // Artificially stress the writer beyond the normal bit budget without changing quantization.
        // Even maximum escape magnitudes in every spectral pair must fit the ADTS length field.
        for (int i = 0; i < FrameSamples; i++) quantized[i] = i % 2 == 0 ? (short)8191 : (short)-8191;
        Verify();
        // A wider stress fixture covers the writer's entire signed short representation.
        for (int i = 0; i < FrameSamples; i++) quantized[i] = i % 2 == 0 ? short.MinValue : short.MaxValue;
        Verify();

        void Verify()
        {
            int maxSfb = (int)buildBands.Invoke(encoder, null)!;
            int rawBits = (int)count.Invoke(encoder, [maxSfb])!;
            object writer = Activator.CreateInstance(writerType, output, 7)!;
            object[] arguments = [writer, 255, maxSfb];
            write.Invoke(encoder, arguments);
            int written = (int)writerType.GetMethod("AlignToByte")!.Invoke(arguments[0], null)!;
            Require(written > 775 && written == 7 + rawBits / 8 && written <= MaxAdtsFrameBytes,
                $"Unexpected stress frame length: {written} bytes (estimated {rawBits} bits).");
        }
    }

    private static byte[] Encode(int rate, int bitrate, float[] samples, int block)
    {
        using var target = new MemoryStream();
        using var encoder = CreateEncoder(target, rate, bitrate);
        var write = EncoderType.GetMethod("WriteSamples")!.CreateDelegate<WriteSamples>(encoder);
        for (int i = 0; i < samples.Length; i += block)
            write(samples.AsSpan(i, Math.Min(block, samples.Length - i)));
        encoder.Dispose();
        Require(target.CanWrite, "AAC encoder closed its output.");
        return target.ToArray();
    }

    private static int CountFrames(ReadOnlySpan<byte> bytes, int sampleRateIndex)
    {
        int offset = 0, frames = 0;
        while (offset < bytes.Length)
        {
            ReadOnlySpan<byte> header = bytes[offset..];
            Require(header.Length >= 7 && header[0] == 0xFF && (header[1] & 0xF1) == 0xF1,
                "Invalid ADTS sync or protection flag.");
            Require(((header[2] >> 2) & 0x0F) == sampleRateIndex &&
                (((header[2] & 1) << 2) | (header[3] >> 6)) == 1, "ADTS rate or channel configuration changed.");
            int size = ((header[3] & 3) << 11) | (header[4] << 3) | (header[5] >> 5);
            Require(size >= 7 && size <= MaxAdtsFrameBytes && size <= header.Length, "Invalid ADTS frame length.");
            offset += size;
            frames++;
        }
        return frames;
    }

    private static IDisposable CreateEncoder(Stream target, int rate, int bitrate) =>
        (IDisposable)Activator.CreateInstance(EncoderType, target, rate, bitrate)!;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
