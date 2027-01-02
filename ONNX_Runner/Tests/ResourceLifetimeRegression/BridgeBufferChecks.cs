using System.Buffers;
using System.Threading.Channels;
using ONNX_Runner.Services.Streaming;

internal static class BridgeBufferChecks
{
    internal static void Run(Action<string, Action> check)
    {
        check("An unused bridge never rents an audio buffer", () =>
        {
            var channel = CreateChannel();
            using var events = new PoolEvents();
            events.Begin();
            using var bridge = new BridgingStream(channel.Writer);
            bridge.Write(ReadOnlySpan<byte>.Empty);
            bridge.Flush();
            Require(bridge.CanWrite && bridge.Length == 0, "An empty bridge is not writable.");
            bridge.Dispose();
            events.End();
            Require(events.RentCount == 0 && events.Outstanding == 0, "An unused bridge rented audio storage.");
            Require(!bridge.CanWrite && !channel.Reader.TryRead(out _), "An empty bridge produced audio.");
        });

        foreach (int size in new[] { 1024, 3000, 8192, 16384 })
            check($"Bridge rents exactly one buffer per transferred chunk at {size} bytes", () =>
            {
                var channel = CreateChannel();
                byte[] input = new byte[2 * size + 12];
                new Random(198).NextBytes(input);
                using var events = new PoolEvents();
                events.Begin();
                using var bridge = new BridgingStream(channel.Writer, size);
                bridge.Write(input.AsSpan(0, size));
                VerifyChunk(channel, input.AsSpan(0, size));
                int idleAfterFullChunk = events.Outstanding;

                bridge.Write(input, size, 13);
                bridge.Flush();
                VerifyChunk(channel, input.AsSpan(size, 13));
                int idleAfterFlush = events.Outstanding;

                bridge.Write(input.AsSpan(size + 13));
                bridge.Dispose();
                VerifyChunk(channel, input.AsSpan(size + 13));
                events.End();

                Require(bridge.Length == input.Length && !bridge.CanWrite && !channel.Reader.TryRead(out _),
                    "The bridge lost, duplicated or changed the chunk boundaries.");
                Require(idleAfterFullChunk == 0 && idleAfterFlush == 0,
                    "The idle bridge retained an unwritten buffer.");
                Require(events.RentCount == 3 && events.Outstanding == 0, "The bridge rented an unused buffer or leaked a lease.");
            });

        check("The final explicit flush leaves no bridge-owned buffer", () =>
        {
            var channel = CreateChannel();
            byte[] input = new byte[37];
            using var events = new PoolEvents();
            events.Begin();
            using var bridge = new BridgingStream(channel.Writer);
            bridge.Write(input);
            bridge.Flush();
            VerifyChunk(channel, input);
            int outstanding = events.Outstanding;
            bridge.Flush();
            bridge.Dispose();
            events.End();
            Require(outstanding == 0 && events.RentCount == 1 && events.Outstanding == 0,
                "Final flush retained or rented unused storage.");
        });

        check("Bridge abort returns only its pending buffer, not the queued audio", () =>
        {
            var channel = CreateChannel();
            byte[] sent = new byte[1024], pending = new byte[17];
            sent.AsSpan().Fill(0x4a);
            pending.AsSpan().Fill(0x85);
            using var events = new PoolEvents();
            events.Begin();
            using var bridge = new BridgingStream(channel.Writer, 1024);
            bridge.Write(sent);
            bridge.Write(pending);
            bridge.Abort();
            bridge.Abort();
            bridge.Dispose();
            Require(!bridge.CanWrite && events.Outstanding == 1, "Abort returned queued audio or retained pending audio.");
            VerifyChunk(channel, sent);
            events.End();
            Require(events.Outstanding == 0 && !channel.Reader.TryRead(out _), "Abort delivered pending audio or leaked a lease.");
            ExpectClosed(bridge);
        });

        foreach (bool flush in new[] { false, true })
            check($"Bridge rejects a failed channel handoff and returns its lease; flush={flush}", () =>
            {
                var channel = CreateChannel();
                byte[] input = new byte[flush ? 17 : 1024];
                using var events = new PoolEvents();
                events.Begin();
                using var bridge = new BridgingStream(channel.Writer, 1024);
                channel.Writer.TryComplete();
                bool failed = false;
                try
                {
                    bridge.Write(input);
                    if (flush) bridge.Flush();
                }
                catch (ChannelClosedException) { failed = true; }
                Require(failed && !bridge.CanWrite, "The closed channel did not propagate its failure.");
                bridge.Abort();
                bridge.Dispose();
                events.End();
                Require(events.Outstanding == 0 && !channel.Reader.TryRead(out _), "Failed handoff leaked or enqueued audio.");
                ExpectClosed(bridge);
            });
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> checkAsync)
    {
        foreach (bool close in new[] { false, true })
            await checkAsync($"A full bridge channel preserves ownership under backpressure; close={close}", async () =>
            {
                var channel = Channel.CreateBounded<(byte[] Buffer, int Length)>(1);
                byte[] first = new byte[1024], second = new byte[1024];
                first.AsSpan().Fill(0x15);
                second.AsSpan().Fill(0x6e);
                using var events = new PoolEvents();
                using var bridge = new BridgingStream(channel.Writer, 1024);
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task? pending = null;
                events.Begin(allThreads: true);
                try
                {
                    bridge.Write(first);
                    pending = Task.Run(() =>
                    {
                        entered.TrySetResult();
                        bridge.Write(second);
                    });
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Require(!pending.IsCompleted, "The full channel did not apply backpressure.");
                    if (close) channel.Writer.TryComplete();
                    else VerifyChunk(channel, first);
                    try
                    {
                        await pending.WaitAsync(TimeSpan.FromSeconds(5));
                        Require(!close, "A closed channel accepted another chunk.");
                    }
                    catch (ChannelClosedException) when (close) { }
                    VerifyChunk(channel, close ? first : second);
                    Require(!channel.Reader.TryRead(out _), "The channel retained an extra chunk.");
                    if (close) Require(!bridge.CanWrite, "Failed handoff did not close the bridge.");
                }
                finally
                {
                    channel.Writer.TryComplete();
                    if (pending != null)
                    {
                        try { await pending.WaitAsync(TimeSpan.FromSeconds(5)); }
                        catch (ChannelClosedException) { }
                    }
                    bridge.Abort();
                    bridge.Dispose();
                    while (channel.Reader.TryRead(out var chunk)) ArrayPool<byte>.Shared.Return(chunk.Buffer);
                    events.End();
                }
                Require(events.Outstanding == 0, "Backpressure left an outstanding buffer.");
            });
    }

    private static Channel<(byte[] Buffer, int Length)> CreateChannel() =>
        Channel.CreateBounded<(byte[] Buffer, int Length)>(8);

    private static void VerifyChunk(Channel<(byte[] Buffer, int Length)> channel, ReadOnlySpan<byte> expected)
    {
        Require(channel.Reader.TryRead(out var chunk), "Expected a queued chunk.");
        try
        {
            Require(chunk.Length == expected.Length && chunk.Buffer.AsSpan(0, chunk.Length).SequenceEqual(expected),
                "The transferred audio changed.");
        }
        finally { ArrayPool<byte>.Shared.Return(chunk.Buffer); }
    }

    private static void ExpectClosed(BridgingStream bridge)
    {
        try { bridge.Write("x"u8); }
        catch (ObjectDisposedException) { return; }
        throw new InvalidOperationException("An abandoned bridge accepted audio.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
