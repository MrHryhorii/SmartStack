using System.Buffers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Models.Requests;
using ONNX_Runner.Services.Audio.Encoding;
using ONNX_Runner.Services.Infrastructure;
using ONNX_Runner.Services.Streaming;
using ONNX_Runner.Services.Synthesis;

internal static class BufferedResponseChecks
{
    internal static async Task Run(Action<string, Action> check, Func<string, Func<Task>, Task> checkAsync)
    {
        check("Buffered transport rents lazily and matches MemoryStream across seek, growth and truncation", () =>
        {
            var pool = new TrackingPool();
            using var actual = new PooledResponseStream(pool);
            using var expected = new MemoryStream();
            Require(actual.ToArray().Length == 0 && pool.Rents == 0, "An empty response rented a buffer.");
            byte[] data = new byte[150000]; new Random(41).NextBytes(data);
            foreach (Stream stream in new Stream[] { expected, actual })
            {
                stream.Write(data.AsSpan(0, 17));
                stream.Seek(65540, SeekOrigin.Begin); stream.WriteByte(123);
                stream.SetLength(70000); stream.Position = 20; stream.Write(data);
                stream.SetLength(37); stream.SetLength(180000);
                stream.Seek(-9, SeekOrigin.End); stream.Write(data, 23, 9);
                stream.Seek(0, SeekOrigin.Begin);
            }
            Require(actual.Length == expected.Length && actual.Position == expected.Position &&
                actual.ToArray().AsSpan().SequenceEqual(expected.ToArray()), "Seeking or growth changed bytes or exposed dirty pooled memory.");
            byte[] read = new byte[180000];
            actual.ReadExactly(read);
            Require(read.AsSpan().SequenceEqual(expected.ToArray()) && actual.ReadByte() == -1, "Read changed the logical extent.");
            Require(pool.Rents >= 2 && pool.Outstanding == 1, "A replaced rental was not released.");
            actual.Dispose(); actual.Dispose();
            Require(pool.Outstanding == 0 && pool.Rents == pool.Returns, "Disposal leaked or duplicated a lease.");
        });

        check("Interleaved buffered responses never share active rentals", () =>
        {
            var pool = new TrackingPool();
            using var first = new PooledResponseStream(pool);
            using var second = new PooledResponseStream(pool);
            byte[] a = new byte[45000], b = new byte[140000];
            a.AsSpan().Fill(0x12); b.AsSpan().Fill(0x34);
            first.Write(a); second.Write(b.AsSpan(0, 70000)); first.Position = 0; first.WriteByte(0x12);
            byte[] finished = first.ToArray(); first.Dispose();
            second.Write(b.AsSpan(70000));
            Require(pool.Outstanding == 1 && finished.AsSpan().SequenceEqual(a) && second.WrittenMemory.Span.SequenceEqual(b),
                "One response corrupted another response's active or completed bytes.");
            second.Dispose();
            Require(pool.Outstanding == 0, "An interleaved response leaked a lease.");
        });

        var native = NativeAudioDependencies.Detect();
        check("A reused dirty buffer exposes only the new response's logical bytes", () =>
        {
            var pool = new TrackingPool();
            byte[] previous = new byte[50000]; previous.AsSpan().Fill(0x7a);
            byte[] completed;
            using (var first = new PooledResponseStream(pool))
            {
                first.Write(previous);
                completed = first.ToArray();
            }
            using (var second = new PooledResponseStream(pool))
            {
                second.WriteByte(0x42);
                second.Position = 8; second.WriteByte(0x24);
                Require(pool.Reuses == 1 && pool.Outstanding == 1, "The fixture must reuse a returned rental.");
                Require(second.ToArray().AsSpan().SequenceEqual(new byte[] { 0x42, 0, 0, 0, 0, 0, 0, 0, 0x24 }),
                    "A shorter response exposed stale bytes.");
                Require(completed.AsSpan().SequenceEqual(previous), "A completed response changed after reuse.");
            }
            Require(pool.Outstanding == 0 && pool.Rents == pool.Returns, "A reused rental was not returned.");
        });

        foreach (AudioFormat format in new[] { AudioFormat.Pcm, AudioFormat.Wav, AudioFormat.Flac, AudioFormat.Opus, AudioFormat.Aac, AudioFormat.Mp3, AudioFormat.B64Json })
        {
            if (!native.IsFormatAvailable(format)) continue;
            byte[] reference = Encode(format);
            foreach (SpeechStreamFormat framing in new[] { SpeechStreamFormat.Audio, SpeechStreamFormat.Sse })
                await checkAsync($"Buffered {format}/{framing} preserves complete codec output and lease ownership", async () =>
                {
                    var pool = new TrackingPool();
                    ResponsePipeline.State state = new() { RawStream = new PooledResponseStream(pool) };
                    var request = Request(format, framing);
                    var plan = Plan(format, framing);
                    using var body = new MemoryStream();
                    var http = new DefaultHttpContext(); http.Response.Body = body;
                    IResult result;
                    try
                    {
                        ResponsePipeline.OpenPayload(ref state, plan);
                        EncodeInto(state.TargetStream!, format);
                        ResponsePipeline.ClosePayload(ref state, plan);
                        Require(pool.Outstanding == 1, "The encoder closed the response-owned lease.");
                        result = await ResponsePipeline.CompleteAsync(state, plan, request, http, default);
                    }
                    finally { ResponsePipeline.Dispose(ref state); }
                    Require(pool.Outstanding == 0, "The completed response retained its staging rental.");

                    // Return poisons the rented bytes. A result that still references the lease will fail.
                    byte[] actual = framing == SpeechStreamFormat.Sse
                        ? DecodeSse(body.ToArray(), format)
                        : result is FileContentHttpResult file ? DecodeFile(file, format) : throw new InvalidOperationException("Missing file result.");
                    Require(Normalize(actual, format).AsSpan().SequenceEqual(Normalize(reference.ToArray(), format)), "The response changed or reused returned bytes.");
                });
        }

        foreach (string scenario in new[] { "success", "cancel", "failure" })
            await checkAsync($"Buffered SSE keeps its lease through an outstanding network write; {scenario}", async () =>
            {
                var pool = new TrackingPool();
                ResponsePipeline.State state = new() { RawStream = new PooledResponseStream(pool) };
                var plan = Plan(AudioFormat.Pcm, SpeechStreamFormat.Sse);
                using var body = new BlockingBody(scenario == "failure");
                using var cancellation = new CancellationTokenSource();
                var http = new DefaultHttpContext(); http.Response.Body = body;
                Task<IResult>? completion = null;
                try
                {
                    ResponsePipeline.OpenPayload(ref state, plan);
                    EncodeInto(state.TargetStream!, AudioFormat.Pcm);
                    completion = ResponsePipeline.CompleteAsync(state, plan, Request(AudioFormat.Pcm, SpeechStreamFormat.Sse), http, cancellation.Token);
                    await body.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Require(!completion.IsCompleted && pool.Outstanding == 1, "The payload lease did not survive a pending network flush.");
                    if (scenario == "cancel") cancellation.Cancel();
                    else body.Release.TrySetResult();
                    try
                    {
                        await completion.WaitAsync(TimeSpan.FromSeconds(5));
                        Require(scenario == "success", "A failed or canceled write reported completion.");
                    }
                    catch (OperationCanceledException) when (scenario == "cancel") { }
                    catch (IOException) when (scenario == "failure") { }
                }
                finally
                {
                    body.Release.TrySetResult(); cancellation.Cancel();
                    if (completion != null) { try { await completion.WaitAsync(TimeSpan.FromSeconds(5)); } catch { } }
                    ResponsePipeline.Dispose(ref state);
                }
                Require(pool.Outstanding == 0, "A finished SSE retained a rental.");
            });
    }

    private static SynthesisRequest Request(AudioFormat format, SpeechStreamFormat framing) =>
        new() { Input = "Buffered response fixture.", Voice = "piper_base", Format = format, Speed = 1, Stream = false, StreamFormat = framing };

    private static ResponsePipeline.Plan Plan(AudioFormat format, SpeechStreamFormat framing) =>
        new(format == AudioFormat.B64Json ? ResponsePipeline.PayloadKind.Base64Json : ResponsePipeline.PayloadKind.Audio,
            framing, false, false, 8192);

    private static byte[] Encode(AudioFormat format)
    {
        using var stream = new MemoryStream();
        EncodeInto(stream, format);
        return stream.ToArray();
    }

    private static void EncodeInto(Stream stream, AudioFormat format)
    {
        // The same deterministic input also forces buffered WAV/PCM to grow beyond 64 KiB.
        float[] samples = new float[48000];
        for (int i = 0; i < samples.Length; i++) samples[i] = .15f * MathF.Sin(i * .137f);
        using var encoder = new AudioStreamManager(format == AudioFormat.B64Json ? AudioFormat.Mp3 : format, 24000, stream);
        for (int i = 0; i < samples.Length; i += 777) encoder.WriteChunk(samples.AsSpan(i, Math.Min(777, samples.Length - i)));
    }

    private static byte[] DecodeFile(FileContentHttpResult file, AudioFormat format)
    {
        Require(file.ContentType == AudioStreamManager.GetMimeType(format), "The MIME type changed.");
        Require(file.FileDownloadName == (format == AudioFormat.B64Json ? null : AudioStreamManager.GetFileName(format)), "The attachment name changed.");
        if (format != AudioFormat.B64Json) return file.FileContents.ToArray();
        using var json = JsonDocument.Parse(file.FileContents);
        return Convert.FromBase64String(json.RootElement.GetProperty("audioContent").GetString()!);
    }

    private static byte[] DecodeSse(byte[] wire, AudioFormat format)
    {
        using var audio = new MemoryStream();
        bool done = false;
        foreach (string line in Encoding.UTF8.GetString(wire).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            Require(!done && line.StartsWith("data: ", StringComparison.Ordinal), "Unexpected SSE frame after completion.");
            using var frame = JsonDocument.Parse(line.AsSpan(6).ToString());
            if (frame.RootElement.GetProperty("type").GetString() == "speech.audio.done") { done = true; continue; }
            string field = format == AudioFormat.B64Json ? "audioContent" : "audio";
            audio.Write(Convert.FromBase64String(frame.RootElement.GetProperty(field).GetString()!));
        }
        Require(done, "Buffered SSE did not report completion.");
        return audio.ToArray();
    }

    private static byte[] Normalize(byte[] bytes, AudioFormat format)
    {
        if (format != AudioFormat.Opus) return bytes;
        for (int offset = 0; offset < bytes.Length;)
        {
            Require(bytes.AsSpan(offset, 4).SequenceEqual("OggS"u8), "Malformed Ogg page.");
            bytes.AsSpan(offset + 14, 4).Clear(); bytes.AsSpan(offset + 22, 4).Clear();
            int count = bytes[offset + 26], length = 0;
            for (int i = 0; i < count; i++) length += bytes[offset + 27 + i];
            offset += 27 + count + length;
        }
        return bytes;
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    private sealed class TrackingPool : ArrayPool<byte>
    {
        private readonly HashSet<byte[]> _active = new();
        private readonly List<byte[]> _free = new();
        internal int Reuses { get; private set; }
        internal int Rents { get; private set; }
        internal int Returns { get; private set; }
        internal int Outstanding => _active.Count;
        public override byte[] Rent(int minimumLength)
        {
            int reuse = _free.FindIndex(array => array.Length >= minimumLength);
            byte[] buffer;
            if (reuse < 0)
            {
                buffer = new byte[minimumLength + 13]; buffer.AsSpan().Fill(0xa5);
            }
            else
            {
                buffer = _free[reuse]; _free.RemoveAt(reuse); Reuses++;
            }
            Require(_active.Add(buffer), "An active rental was issued twice.");
            Rents++; return buffer;
        }
        public override void Return(byte[] array, bool clearArray = false)
        {
            Require(_active.Remove(array), "The buffer was returned twice or to the wrong pool.");
            array.AsSpan().Fill(0xdd); _free.Add(array); Returns++;
        }
    }

    private sealed class BlockingBody(bool fail) : MemoryStream
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult(); await Release.Task.WaitAsync(cancellationToken);
            if (fail) throw new IOException("Controlled response write failure.");
            base.Write(buffer.Span);
        }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }
}
