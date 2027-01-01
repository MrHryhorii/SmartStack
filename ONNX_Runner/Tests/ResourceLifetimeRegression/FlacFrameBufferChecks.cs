using System.Buffers.Binary;
using System.Reflection;
using ONNX_Runner.Services.Audio.Encoding;

internal static class FlacFrameBufferChecks
{
    private const int BlockSize = 576;
    private const int MaxFrameBytes = 1170;
    private static readonly Type EncoderType = typeof(AudioStreamManager).Assembly
        .GetType("ONNX_Runner.Services.Audio.Encoding.FlacStreamEncoder")!;
    private static readonly FieldInfo OutputBuffer = EncoderType.GetField("_outputBuffer", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo FrameNumber = EncoderType.GetField("_frameNumber", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private delegate void WriteSamples(ReadOnlySpan<short> samples);

    public static void Run(Action<string, Action> check)
    {
        check("FLAC output lease is bounded by a maximum verbatim frame", () =>
        {
            using var target = new MemoryStream();
            using var events = new PoolEvents();
            events.Begin();
            using var encoder = CreateEncoder(target, 24000);
            byte[] buffer = (byte[])OutputBuffer.GetValue(encoder)!;
            encoder.Dispose();
            events.End();
            Require(buffer.Length >= MaxFrameBytes && buffer.Length <= 2048,
                $"Unexpected FLAC output buffer capacity: {buffer.Length} bytes.");
            Require(events.WasReturned(buffer) && events.Outstanding == 0 && target.CanWrite,
                "A FLAC encoder lease was retained or the transport was closed.");
        });

        foreach (int length in new[] { 1, 17, 255, 256, 257, 575, 576 })
        {
            check($"FLAC maximum frame number and explicit rate fit the bound ({length} samples)", () =>
            {
                using var target = new MemoryStream();
                using var encoder = CreateEncoder(target, 12345);
                FrameNumber.SetValue(encoder, 0x7FFFFFFFu);
                var write = EncoderType.GetMethod("WriteSamples")!.CreateDelegate<WriteSamples>(encoder);
                short[] samples = Enumerable.Range(0, length)
                    .Select(i => i % 2 == 0 ? short.MinValue : short.MaxValue).ToArray();
                write(samples);
                encoder.Dispose();

                ReadOnlySpan<byte> frame = target.ToArray().AsSpan(42);
                int headerBytes = HeaderLength(frame);
                Require(frame[2] % 16 == 13 && (frame[4] & 0xFC) == 0xFC,
                    "Maximum frame number or explicit rate fixture was not exercised.");
                int type = (frame[headerBytes] >> 1) & 0x3F;
                Require(type == (length == 1 ? 0 : 1), "Expected constant or maximum-size verbatim subframe.");
                Require(frame.Length == headerBytes + 1 + sizeof(short) * length + sizeof(ushort)
                    && frame.Length <= MaxFrameBytes, $"Unexpected encoded frame length: {frame.Length}.");
                int sampleOffset = headerBytes + 1;
                for (int i = 0; i < length; i++)
                    Require(BinaryPrimitives.ReadInt16BigEndian(frame.Slice(sampleOffset + 2 * i, 2)) == samples[i],
                        "Maximum-size frame lost sample data.");
                ulong metadata = BinaryPrimitives.ReadUInt64BigEndian(target.ToArray().AsSpan(18, 8));
                Require((metadata & 0xFFFFFFFFFUL) == (ulong)length, "STREAMINFO sample count changed.");
            });
        }

        check("FLAC fixed-predictor subframe fits the verbatim bound", () =>
        {
            using var target = new MemoryStream();
            using var encoder = CreateEncoder(target, 12345);
            FrameNumber.SetValue(encoder, 0x7FFFFFFFu);
            var write = EncoderType.GetMethod("WriteSamples")!.CreateDelegate<WriteSamples>(encoder);
            short[] samples = Enumerable.Range(0, BlockSize - 1).Select(i => (short)(i * 32 - 10000)).ToArray();
            write(samples);
            encoder.Dispose();
            ReadOnlySpan<byte> frame = target.ToArray().AsSpan(42);
            int headerBytes = HeaderLength(frame);
            int type = (frame[headerBytes] >> 1) & 0x3F;
            Require(type is >= 8 and <= 10, "Fixed-predictor fixture was not exercised.");
            Require(frame.Length <= headerBytes + 1 + sizeof(short) * samples.Length + sizeof(ushort),
                "Fixed-predictor frame exceeded its verbatim alternative.");
        });

        foreach (bool finalize in new[] { false, true })
        {
            check($"FLAC {(finalize ? "final" : "full")} frame failure returns the bounded output lease", () =>
            {
                using var target = new TestStream(1);
                using var events = new PoolEvents();
                events.Begin();
                using var encoder = CreateEncoder(target, 24000);
                var write = EncoderType.GetMethod("WriteSamples")!.CreateDelegate<WriteSamples>(encoder);
                var abort = EncoderType.GetMethod("Abort")!.CreateDelegate<Action>(encoder);
                byte[] buffer = (byte[])OutputBuffer.GetValue(encoder)!;
                bool failed = false;
                try
                {
                    write(new short[finalize ? BlockSize - 1 : BlockSize]);
                    if (finalize) encoder.Dispose();
                }
                catch (IOException) { failed = true; }
                finally { abort(); encoder.Dispose(); events.End(); }
                Require(failed && events.WasReturned(buffer) && events.Outstanding == 0 && !target.Closed,
                    "Failed FLAC frame retained a lease or closed its transport.");
            });
        }
    }

    private static IDisposable CreateEncoder(Stream target, int rate) =>
        (IDisposable)Activator.CreateInstance(EncoderType, target, rate)!;

    // Return the subframe offset, including the header CRC.
    private static int HeaderLength(ReadOnlySpan<byte> frame)
    {
        Require(frame[0] == 0xFF && frame[1] == 0xF8, "Missing FLAC frame sync.");
        int numberBytes = 1;
        if ((frame[4] & 0x80) != 0)
        {
            numberBytes = 0;
            for (int bit = 7; bit >= 0 && (frame[4] & (1 << bit)) != 0; bit--) numberBytes++;
        }
        int blockCode = frame[2] >> 4;
        int rateCode = frame[2] & 0x0F;
        return 4 + numberBytes
            + (blockCode == 6 ? 1 : blockCode == 7 ? 2 : 0)
            + (rateCode == 12 ? 1 : rateCode is 13 or 14 ? 2 : 0) + 1;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
