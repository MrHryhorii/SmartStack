using System.Buffers.Binary;
using System.Reflection;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Services.Audio.Encoding;

internal static class FlacChecksumChecks
{
    private static readonly Type EncoderType = typeof(AudioStreamManager).Assembly
        .GetType("ONNX_Runner.Services.Audio.Encoding.FlacStreamEncoder")!;
    private delegate byte Crc8(ReadOnlySpan<byte> data);
    private delegate ushort Crc16(ReadOnlySpan<byte> data);
    private static readonly Crc8 HeaderCrc = EncoderType.GetMethod("ComputeCrc8", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Crc8>();
    private static readonly Crc16 FrameCrc = EncoderType.GetMethod("ComputeCrc16", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Crc16>();

    public static void Run(Action<string, Action> check)
    {
        check("FLAC CRC check vectors preserve the non-reflected polynomials and initial states", () =>
        {
            Require(HeaderCrc([]) == 0 && FrameCrc([]) == 0, "Empty CRC changed.");
            Require(HeaderCrc("123456789"u8) == 0xF4 && FrameCrc("123456789"u8) == 0xFEE8,
                "Known CRC check vector changed.");
        });

        check("FLAC CRC table transitions match the independent bit reference for every byte pair", () =>
        {
            Span<byte> data = stackalloc byte[2];
            for (int first = 0; first < 256; first++)
            {
                data[0] = (byte)first;
                Verify(data[..1]);
                for (int second = 0; second < 256; second++)
                {
                    data[1] = (byte)second;
                    Verify(data);
                }
            }
        });

        foreach (int size in new[] { 3, 7, 9, 15, 16, 17, 255, 256, 576, 1152, 16384 })
        {
            check($"FLAC CRC reference agreement for {size}-byte regions", () =>
            {
                byte[] bytes = new byte[size + 6];
                var random = new Random(size);
                foreach (byte pattern in new byte[] { 0, 255, 0xAA, 0x55 })
                {
                    bytes.AsSpan().Fill(pattern);
                    Verify(bytes.AsSpan(3, size));
                }
                random.NextBytes(bytes);
                byte[] copy = (byte[])bytes.Clone();
                Verify(bytes.AsSpan(3, size));
                Require(bytes.AsSpan().SequenceEqual(copy), "CRC changed its input or adjacent bytes.");
            });
        }

        foreach (int rate in new[] { 22050, 48000, 123000, 12345, 123450, 123457 })
        {
            check($"FLAC emitted frame checksums and final block remain valid at {rate} Hz", () =>
                VerifyFrames(rate, 4 * 576 + 17));
        }
        check("FLAC checksums handle multi-byte frame numbers", () => VerifyFrames(24000, 130 * 576 + 1));
        check("FLAC checksum tables remain safe under independent parallel encoding", () =>
            Parallel.For(0, 8, i => VerifyFrames(i % 2 == 0 ? 22050 : 48000, 3 * 576 + i)));
    }

    private static void Verify(ReadOnlySpan<byte> bytes)
    {
        Require(HeaderCrc(bytes) == Reference(bytes, 8, 0x07), "CRC-8 differs from bit reference.");
        Require(FrameCrc(bytes) == Reference(bytes, 16, 0x8005), "CRC-16 differs from bit reference.");
    }

    private static uint Reference(ReadOnlySpan<byte> bytes, int width, uint polynomial)
    {
        uint crc = 0;
        uint highBit = 1u << (width - 1);
        uint mask = (1u << width) - 1;
        foreach (byte value in bytes)
        {
            for (int bit = 7; bit >= 0; bit--)
            {
                bool feedback = ((crc & highBit) != 0) ^ ((value & (1 << bit)) != 0);
                crc = (crc << 1) & mask;
                if (feedback) crc ^= polynomial;
            }
        }
        return crc;
    }

    private static void VerifyFrames(int rate, int length)
    {
        using var target = new FrameCaptureStream();
        using var manager = new AudioStreamManager(AudioFormat.Flac, rate, target);
        float[] source = new float[length];
        var random = new Random(rate);
        for (int i = 0; i < source.Length; i++)
        {
            source[i] = ((i / 576) % 4) switch
            {
                0 => 0f,
                1 => (float)(.6 * Math.Sin(i * .041)),
                2 => (float)(random.NextDouble() * 2 - 1),
                _ => i % 2 == 0 ? -1f : 1f
            };
        }
        for (int offset = 0; offset < source.Length; offset += 317)
            manager.WriteChunk(source.AsSpan(offset, Math.Min(317, source.Length - offset)));
        manager.Dispose();
        Require(manager.SamplesWritten == length && target.CanWrite, "Sample count or transport ownership changed.");
        Require(target.Writes.Count == 1 + (length + 575) / 576, "Unexpected FLAC frame count.");
        Require(target.Writes[0].AsSpan(0, 4).SequenceEqual("fLaC"u8), "Missing FLAC marker.");

        foreach (byte[] frame in target.Writes.Skip(1))
        {
            Require(frame[0] == 0xFF && frame[1] == 0xF8, "Missing frame sync.");
            int numberBytes = 1;
            if ((frame[4] & 0x80) != 0)
            {
                numberBytes = 0;
                for (int bit = 7; bit >= 0 && (frame[4] & (1 << bit)) != 0; bit--) numberBytes++;
            }
            int blockCode = frame[2] >> 4;
            int rateCode = frame[2] & 0x0F;
            int headerLength = 4 + numberBytes
                + (blockCode == 6 ? 1 : blockCode == 7 ? 2 : 0)
                + (rateCode == 12 ? 1 : rateCode is 13 or 14 ? 2 : 0);
            Require(Reference(frame.AsSpan(0, headerLength), 8, 0x07) == frame[headerLength],
                "Emitted frame header checksum differs.");
            Require(Reference(frame.AsSpan(0, frame.Length - 2), 16, 0x8005) ==
                BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(frame.Length - 2)),
                "Emitted frame checksum differs.");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class FrameCaptureStream : Stream
    {
        public List<byte[]> Writes { get; } = [];
        private bool _disposed;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => !_disposed;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer) => Writes.Add(buffer.ToArray());
        protected override void Dispose(bool disposing) { _disposed = true; base.Dispose(disposing); }
    }
}
