using System.Buffers.Binary;
using System.Reflection;
using ONNX_Runner.Services.Audio.Encoding;

internal static class OggPageChecks
{
    private static readonly Type MuxerType = typeof(AudioStreamManager)
        .GetNestedType("OggOpusMuxer", BindingFlags.NonPublic)!;
    private delegate void WritePacket(ReadOnlySpan<byte> packet, long granule);

    public static void Run(Action<string, Action> check)
    {
        check("Ogg pending payload lease is bounded by five maximum Opus packets", () =>
        {
            using var target = new MemoryStream();
            using var events = new PoolEvents();
            events.Begin();
            using var muxer = CreateMuxer(target, "Test vendor");
            byte[] payload = (byte[])MuxerType.GetField("_pagePayload", BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(muxer)!;
            muxer.Dispose();
            events.End();

            Require(payload.Length >= 5 * 1275 && payload.Length <= 8192,
                $"Unexpected pending payload capacity: {payload.Length} bytes.");
            Require(events.WasReturned(payload) && events.Outstanding == 0, "A muxer lease was not returned.");
        });

        foreach (int vendorLength in new[] { 12, 8000 })
        {
            check($"Ogg maximum packet pages preserve lacing, CRC, flushes and EOS (vendor {vendorLength})", () =>
                VerifyPages(vendorLength));
        }

        foreach (int allowedWrites in Enumerable.Range(0, 6))
        {
            check($"Ogg standalone header write failure {allowedWrites} returns both leases", () =>
            {
                using var target = new TestStream(allowedWrites);
                using var events = new PoolEvents();
                events.Begin();
                Exception? error = null;
                try { using var muxer = CreateMuxer(target, new string('v', 8000)); }
                catch (TargetInvocationException exception) { error = exception.InnerException; }
                finally { events.End(); }
                Require(error is IOException, "The fixture did not fail during Ogg header writing.");
                Require(events.Outstanding == 0 && !target.Closed, "The failed muxer retained a lease or closed its target.");
            });
        }

        foreach (bool finalize in new[] { false, true })
        {
            check($"Ogg {(finalize ? "final" : "intermediate")} page write fault releases the payload", () =>
            {
                using var target = new TestStream(6);
                using var events = new PoolEvents();
                events.Begin();
                using var muxer = CreateMuxer(target, "Test vendor");
                var write = MuxerType.GetMethod("WriteAudioPacket")!.CreateDelegate<WritePacket>(muxer);
                var complete = MuxerType.GetMethod("Complete")!.CreateDelegate<Action<long>>(muxer);
                byte[] packet = new byte[1275];
                for (int i = 1; i <= 5; i++) write(packet, i * 960L);
                bool failed = false;
                try
                {
                    if (finalize) complete(4800);
                    else write(packet, 5760);
                }
                catch (IOException) { failed = true; }
                finally { muxer.Dispose(); events.End(); }
                Require(failed && events.Outstanding == 0 && !target.Closed, "Failed Ogg page retained a lease or closed its target.");
            });
        }
    }

    private static void VerifyPages(int vendorLength)
    {
        using var target = new FlushCountingStream();
        using var muxer = CreateMuxer(target, new string('v', vendorLength));
        var write = MuxerType.GetMethod("WriteAudioPacket")!.CreateDelegate<WritePacket>(muxer);
        var complete = MuxerType.GetMethod("Complete")!.CreateDelegate<Action<long>>(muxer);
        int[] sizes = [1275, 1275, 1275, 1275, 1275, 255, 256, 1, 1274, 1275, 1275];
        byte[][] packets = sizes.Select((size, index) => Enumerable.Range(0, size)
            .Select(value => unchecked((byte)(value + index * 17))).ToArray()).ToArray();
        long headerLength = target.Length;
        Require(target.FlushCount == 0, "Headers were flushed prematurely.");
        for (int i = 0; i < packets.Length; i++)
        {
            write(packets[i], (i + 1) * 960L);
            Require(target.FlushCount == i / 5, "Pending-page streaming behavior changed.");
            if (i < 5) Require(target.Length == headerLength, "The first audio page was emitted prematurely.");
        }
        complete(10400);
        Require(target.FlushCount == 4, "Final page and completion flush counts changed.");
        byte[] output = target.ToArray();
        int position = 0, page = 0, packetIndex = 0;
        uint serial = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(14, 4));
        while (position < output.Length)
        {
            ReadOnlySpan<byte> header = output.AsSpan(position, 27);
            Require(header[..4].SequenceEqual("OggS"u8), "Missing page marker.");
            Require(BinaryPrimitives.ReadUInt32LittleEndian(header[14..]) == serial, "Serial changed.");
            Require(BinaryPrimitives.ReadUInt32LittleEndian(header[18..]) == (uint)page, "Page sequence changed.");
            ReadOnlySpan<byte> lacing = output.AsSpan(position + 27, header[26]);
            int payloadLength = 0;
            foreach (byte segment in lacing) payloadLength += segment;
            ReadOnlySpan<byte> payload = output.AsSpan(position + 27 + lacing.Length, payloadLength);
            int pageLength = 27 + lacing.Length + payloadLength;
            Require(Crc(output.AsSpan(position, pageLength)) == BinaryPrimitives.ReadUInt32LittleEndian(header[22..]),
                "Invalid page checksum.");

            if (page == 0)
                Require(header[5] == 2 && payload[..8].SequenceEqual("OpusHead"u8), "Identification page changed.");
            else if (page == 1)
                Require(header[5] == 0 && payload[..8].SequenceEqual("OpusTags"u8) &&
                    payload.Length == 16 + vendorLength, "Standalone tags page was truncated.");
            else
            {
                int expectedPackets = page == 4 ? 1 : 5;
                int start = 0, size = 0, count = 0;
                foreach (byte segment in lacing)
                {
                    size += segment;
                    if (segment == 255) continue;
                    Require(payload.Slice(start, size).SequenceEqual(packets[packetIndex++]), "Packet bytes or lacing changed.");
                    start += size;
                    size = 0;
                    count++;
                }
                Require(count == expectedPackets && start == payload.Length && size == 0, "Packet boundaries changed.");
                long expectedGranule = page switch { 2 => 4800, 3 => 9600, _ => 10400 };
                Require(BinaryPrimitives.ReadInt64LittleEndian(header[6..]) == expectedGranule &&
                    header[5] == (page == 4 ? 4 : 0), "Granule position or EOS changed.");
            }
            position += pageLength;
            page++;
        }
        Require(page == 5 && packetIndex == packets.Length, "Unexpected page or packet count.");
        muxer.Dispose();
        Require(target.CanWrite, "The muxer closed its transport.");
    }

    private static IDisposable CreateMuxer(Stream target, string vendor) =>
        (IDisposable)Activator.CreateInstance(MuxerType, target, 48000, (byte)1, (ushort)312, vendor)!;

    private static uint Crc(ReadOnlySpan<byte> page)
    {
        uint crc = 0;
        for (int i = 0; i < page.Length; i++)
        {
            crc ^= (uint)(i is >= 22 and <= 25 ? 0 : page[i]) << 24;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04C11DB7u : crc << 1;
        }
        return crc;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class FlushCountingStream : MemoryStream
    {
        public int FlushCount { get; private set; }
        public override void Flush() => FlushCount++;
    }
}
