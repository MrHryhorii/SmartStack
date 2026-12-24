using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.ML.OnnxRuntime;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services.Audio;
using ONNX_Runner.Services.Cloning;
using ONNX_Runner.Services.Inference;
using ONNX_Runner.Services.Synthesis;
using ONNX_Runner.Services.Infrastructure;

int checks = 0, failures = 0;
OrtEnv.Instance().DisableTelemetryEvents();
await Check("Missing and explicit ParallelChunks configuration bind predictably", () =>
{
    using var missing = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection().Build();
    using var enabled = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["ClonerSettings:ParallelChunks"] = "true"
    }).Build();
    var absent = missing.GetSection("ClonerSettings").Get<ClonerSettings>() ?? new ClonerSettings();
    Require(!absent.ParallelChunks && enabled.GetSection("ClonerSettings").Get<ClonerSettings>()!.ParallelChunks,
        "Missing configuration enabled parallel chunks or explicit true was ignored.");
    return Task.CompletedTask;
});

await Check("CPU budgets retain explicit and automatic hardware limits", () =>
{
    foreach (var (configured, intra, processors, expected) in new[]
    {
        (2, 4, 9, 2), (20, 4, 9, 9), (0, 4, 9, 2), (-1, 2, 9, 4),
        (0, 0, 9, 1), (0, 20, 9, 1), (2, 4, 1, 1)
    }) Require(InferenceConcurrencyLimits.CpuRequests(configured, intra, processors) == expected,
        "CPU admission and cloning budgets disagree.");
    return Task.CompletedTask;
});

await CloningCapacityChecks.Run((name, action) => Check(name, action));

await Check("Global FIFO skips canceled waiters and does not bypass earlier requests", async () =>
{
    using var gate = new VoiceCloningGate(1);
    using var canceled = new CancellationTokenSource();
    var held = await gate.EnterAsync(default);
    Task<VoiceCloningGate.Lease> first = gate.EnterAsync(default).AsTask();
    Task<VoiceCloningGate.Lease> middle = gate.EnterAsync(canceled.Token).AsTask();
    Task<VoiceCloningGate.Lease> last = gate.EnterAsync(default).AsTask();
    canceled.Cancel();
    await Throws<OperationCanceledException>(() => middle);
    Require(!first.IsCompleted && !last.IsCompleted, "An active native slot was reused.");
    held.Dispose();
    using (await first) Require(!last.IsCompleted, "A later request bypassed the first waiter.");
    using (await last) { }
    using var recovered = await gate.EnterAsync(default);
});

foreach (bool parallel in new[] { false, true })
foreach (int slots in new[] { 1, 2, 3 })
{
    await Check($"Two requests share {slots} slots with ParallelChunks={parallel}", async () =>
    {
        using var gate = new VoiceCloningGate(slots);
        using var executors = new ComputeExecutors(2, 1, gate.Capacity);
        using var execution = executors.Enter();
        int active = 0, peak = 0;
        (float[] Buffer, int Length) Convert(float[] spectrum, int frames, int bins)
        {
            if (parallel && slots > 1)
                Require(!Thread.CurrentThread.IsThreadPoolThread, "Parallel native conversion ran on the shared HTTP pool.");
            int current = Interlocked.Increment(ref active);
            int previous;
            do { previous = Volatile.Read(ref peak); }
            while (previous < current && Interlocked.CompareExchange(ref peak, current, previous) != previous);
            try { Thread.Sleep(4); return Copy(spectrum, frames * bins); }
            finally { Interlocked.Decrement(ref active); }
        }
        var a = new VoiceCloningPipeline(gate, Processor(), null, execution, Convert);
        var b = new VoiceCloningPipeline(gate, Processor(), null, execution, Convert);
        var results = await Task.WhenAll(Read(a, Source(16), parallel), Read(b, Source(9, 20), parallel));
        Require(peak <= slots && peak > 0 && active == 0, "The global cloning budget was exceeded or leaked.");
        Require(results[0].Count == 16 && results[1].Count == 9, "Chunks crossed requests or disappeared.");
        Require(results[0][0].Samples[0] != results[1][0].Samples[0], "Request-local voice data was mixed.");
        if (!parallel) Require(peak <= 2, "Sequential mode ran multiple chunks of one request.");
    });
}

await Check("One request can use every slot of a larger global budget", async () =>
{
    using var gate = new VoiceCloningGate(12);
    using var executors = new ComputeExecutors(2, 1, gate.Capacity);
    using var execution = executors.Enter();
    using var started = new CountdownEvent(12);
    using var release = new ManualResetEventSlim();
    var pipeline = new VoiceCloningPipeline(gate, Processor(), null, execution, (data, frames, bins) =>
    {
        started.Signal();
        Require(release.Wait(TimeSpan.FromSeconds(3)), "The full-budget fixture timed out.");
        return Copy(data, frames * bins);
    });
    Task<List<ChunkResult>> reading = Read(pipeline, Source(12), true);
    try
    {
        Require(started.Wait(TimeSpan.FromSeconds(3)), "Free cloning slots remained unused.");
    }
    finally
    {
        release.Set();
    }
    Require((await reading).Count == 12, "The larger budget lost output.");
});

await Check("Out-of-order completion preserves samples, chunk order and sentence flags", async () =>
{
    using var gate = new VoiceCloningGate(3);
    using var executors = new ComputeExecutors(2, 1, gate.Capacity);
    using var execution = executors.Enter();
    using var secondFinished = new ManualResetEventSlim();
    var completed = new ConcurrentQueue<int>();
    var baseline = new VoiceCloningPipeline(gate, Processor(), null, execution, (data, frames, bins) => Copy(data, frames * bins));
    var expected = await Read(baseline, Source(8), false);
    var parallel = new VoiceCloningPipeline(gate, Processor(), null, execution, (data, frames, bins) =>
    {
        int marker = (int)MathF.Round(data[0] / 4);
        if (marker == 1) Require(secondFinished.Wait(TimeSpan.FromSeconds(3)), "A second free slot was not used.");
        var result = Copy(data, frames * bins);
        completed.Enqueue(marker);
        if (marker == 2) secondFinished.Set();
        return result;
    });
    var actual = await Read(parallel, Source(8), true);
    Require(completed.TryPeek(out int first) && first != 1, "The fixture did not force out-of-order work.");
    Equal(expected, actual);
});

await Check("A slow first chunk bounds completed results and input preparation", async () =>
{
    using var gate = new VoiceCloningGate(3);
    using var executors = new ComputeExecutors(2, 1, gate.Capacity);
    using var execution = executors.Enter();
    using var release = new ManualResetEventSlim();
    var twoFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int produced = 0, finished = 0;
    var pipeline = new VoiceCloningPipeline(gate, Processor(), null, execution, (data, frames, bins) =>
    {
        if (data[0] < 6) Require(release.Wait(TimeSpan.FromSeconds(3)), "Slow-clone fixture timed out.");
        else if (Interlocked.Increment(ref finished) == 2) twoFinished.TrySetResult();
        return Copy(data, frames * bins);
    });
    Task<List<ChunkResult>> reading = Read(pipeline, Source(100, onProduced: () => Interlocked.Increment(ref produced)), true);
    try
    {
        await twoFinished.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(30);
        Require(Volatile.Read(ref produced) <= 4, "Completed chunks allowed unbounded input preparation.");
    }
    finally { release.Set(); }
    Require((await reading).Count == 100, "The bounded window lost output.");
});

await Check("A failed conversion does not stop another request or leak a slot", async () =>
{
    using var gate = new VoiceCloningGate(2);
    using var executors = new ComputeExecutors(2, 1, gate.Capacity);
    using var execution = executors.Enter();
    var broken = new VoiceCloningPipeline(gate, Processor(), null, execution, (data, frames, bins) =>
        data[0] > 6 ? throw new InvalidDataException("Injected conversion failure.") : Copy(data, frames * bins));
    var healthy = new VoiceCloningPipeline(gate, Processor(), null, execution, (data, frames, bins) => Copy(data, frames * bins));
    Task failed = Throws<InvalidDataException>(() => Read(broken, Source(12), true));
    var result = Read(healthy, Source(12, 20), true);
    await failed;
    Require((await result).Count == 12, "A request failure interrupted another voice.");
    using var first = await gate.EnterAsync(default);
    using var second = await gate.EnterAsync(default);
});

foreach (bool parallel in new[] { false, true })
{
    await Check($"Cancellation retains active native input and its slot; parallel={parallel}", async () =>
    {
        using var gate = new VoiceCloningGate(2);
        using var executors = new ComputeExecutors(2, 1, gate.Capacity);
        using var execution = executors.Enter();
        using var stop = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool intact = false;
        var pipeline = new VoiceCloningPipeline(gate, Processor(), null, execution, (data, frames, bins) =>
        {
            float[] snapshot = data.AsSpan(0, frames * bins).ToArray();
            entered.TrySetResult();
            Require(release.Wait(TimeSpan.FromSeconds(3)), "Native-call fixture timed out.");
            intact = data.AsSpan(0, frames * bins).SequenceEqual(snapshot);
            return Copy(data, frames * bins);
        });
        Task reading = Task.Run(() => Read(pipeline, Source(1), parallel, stop.Token));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        using var otherSlot = await gate.EnterAsync(default);
        Task<VoiceCloningGate.Lease> waiting = gate.EnterAsync(default).AsTask();
        try
        {
            stop.Cancel();
            Require(!waiting.IsCompleted && !reading.IsCompleted, "Cancellation released a running native call.");
        }
        finally { release.Set(); }
        await Throws<OperationCanceledException>(() => reading);
        using var recovered = await waiting;
        Require(intact, "A canceled native input was returned to the pool before Run ended.");
    });
}

await Check("Cancellation while queued avoids inference and leaves other work usable", async () =>
{
    using var gate = new VoiceCloningGate(1);
    using var executors = new ComputeExecutors(2, 1, gate.Capacity);
    using var execution = executors.Enter();
    using var stop = new CancellationTokenSource();
    using var held = await gate.EnterAsync(default);
    int calls = 0;
    var pipeline = new VoiceCloningPipeline(gate, Processor(), null, execution, (data, frames, bins) =>
    {
        Interlocked.Increment(ref calls);
        return Copy(data, frames * bins);
    });
    Task reading = Read(pipeline, Source(3), true, stop.Token);
    stop.Cancel();
    await Throws<OperationCanceledException>(() => reading);
    Require(calls == 0, "A canceled queued request reached inference.");
});

await Check("Abandoning the output waits for owned work and returns every global slot", async () =>
{
    using var gate = new VoiceCloningGate(3);
    using var executors = new ComputeExecutors(2, 1, gate.Capacity);
    using var execution = executors.Enter();
    var pipeline = new VoiceCloningPipeline(gate, Processor(), null, execution, (data, frames, bins) => Copy(data, frames * bins));
    await using (var reader = pipeline.ProcessAsync(Source(20), true, default).GetAsyncEnumerator())
    {
        Require(await reader.MoveNextAsync(), "No first chunk was produced.");
        ArrayPool<float>.Shared.Return(reader.Current.Buffer);
    }
    using var first = await gate.EnterAsync(default);
    using var second = await gate.EnterAsync(default);
    using var third = await gate.EnterAsync(default);
});

await Check("A source failure remains visible after already queued conversions", async () =>
{
    using var gate = new VoiceCloningGate(2);
    using var executors = new ComputeExecutors(2, 1, gate.Capacity);
    using var execution = executors.Enter();
    var pipeline = new VoiceCloningPipeline(gate, Processor(), null, execution, (data, frames, bins) => Copy(data, frames * bins));
    await Throws<InvalidDataException>(() => Read(pipeline, BrokenSource(), true));
    using var first = await gate.EnterAsync(default);
    using var second = await gate.EnterAsync(default);
});

foreach (bool parallel in new[] { false, true })
{
    await Check($"Short PCM fallback and ordered input resampling remain equivalent; parallel={parallel}", async () =>
    {
        using var gate = new VoiceCloningGate(3);
        using var executors = new ComputeExecutors(2, 1, gate.Capacity);
        using var execution = executors.Enter();
        var baseline = new VoiceCloningPipeline(gate, Processor(), new AudioResampler(16000, 22050), execution,
            (data, frames, bins) => Copy(data, frames * bins));
        var pipeline = new VoiceCloningPipeline(gate, Processor(), new AudioResampler(16000, 22050), execution,
            (data, frames, bins) => Copy(data, frames * bins));
        Equal(await Read(baseline, Source(6, length: 1), false), await Read(pipeline, Source(6, length: 1), parallel));
        Equal(await Read(baseline, Source(6), false), await Read(pipeline, Source(6), parallel));
        Require((await Read(pipeline, Source(0), parallel)).Count == 0, "Empty input produced audio.");
    });
}

await Check("Closing the global gate waits for active inference and rejects queued work", async () =>
{
    var gate = new VoiceCloningGate(1);
    var held = await gate.EnterAsync(default);
    Task<VoiceCloningGate.Lease> waiting = gate.EnterAsync(default).AsTask();
    Task closing = Task.Run(gate.Dispose);
    try
    {
        await Throws<ObjectDisposedException>(() => waiting);
        Require(!closing.IsCompleted, "Shutdown disposed an active inference slot.");
    }
    finally { held.Dispose(); }
    await closing;
    await Throws<ObjectDisposedException>(() => gate.EnterAsync(default).AsTask());
});

await ProcessingRateChecks.Run((name, action) => Check(name, action));

if (args.Length == 1) await RealModelChecks.Run(args[0],
    (name, action) => Check(name, action, TimeSpan.FromMinutes(3)));
else if (args.Length != 0) throw new ArgumentException("Usage: CloningPipelineRegression [model-directory]");
Console.WriteLine(JsonSerializer.Serialize(new { Checks = checks, Failures = failures }));
return failures == 0 ? 0 : 1;

async Task Check(string name, Func<Task> action, TimeSpan? timeout = null)
{
    checks++;
    try { await action().WaitAsync(timeout ?? TimeSpan.FromSeconds(20)); Console.WriteLine("PASS " + name); }
    catch (Exception error) { failures++; Console.Error.WriteLine("FAIL " + name + ": " + error); }
}

static AudioProcessor Processor() => new(new ToneConfig { Data = { FilterLength = 8, HopLength = 2 } });
static (float[] Buffer, int Length) Copy(float[] data, int length)
{
    float[] buffer = ArrayPool<float>.Shared.Rent(length);
    data.AsSpan(0, length).CopyTo(buffer);
    return (buffer, length);
}
static async IAsyncEnumerable<AudioChunk> Source(int count, int offset = 0, int length = 64,
    Action? onProduced = null, [EnumeratorCancellation] CancellationToken token = default)
{
    for (int i = 1; i <= count; i++)
    {
        token.ThrowIfCancellationRequested();
        float[] buffer = ArrayPool<float>.Shared.Rent(length);
        buffer.AsSpan(0, length).Fill(i + offset);
        onProduced?.Invoke();
        yield return new AudioChunk(buffer, length, i % 2 == 0);
    }
    await Task.CompletedTask;
}
static async IAsyncEnumerable<AudioChunk> BrokenSource()
{
    await foreach (var chunk in Source(1)) yield return chunk;
    throw new InvalidDataException("Injected Piper failure.");
}
static async Task<List<ChunkResult>> Read(VoiceCloningPipeline pipeline, IAsyncEnumerable<AudioChunk> source,
    bool parallel, CancellationToken token = default)
{
    var result = new List<ChunkResult>();
    await foreach (var chunk in pipeline.ProcessAsync(source, parallel, token))
    {
        try
        {
            token.ThrowIfCancellationRequested();
            result.Add(new ChunkResult(chunk.Buffer.AsSpan(0, chunk.Length).ToArray(), chunk.IsSentenceFinished));
        }
        finally { ArrayPool<float>.Shared.Return(chunk.Buffer); }
    }
    return result;
}
static void Equal(List<ChunkResult> expected, List<ChunkResult> actual)
{
    Require(actual.Count == expected.Count, "The output chunk count changed.");
    for (int i = 0; i < expected.Count; i++)
        Require(expected[i].Finished == actual[i].Finished && expected[i].Samples.AsSpan().SequenceEqual(actual[i].Samples),
            "Parallel processing changed chunk order, samples or sentence context.");
}
static async Task Throws<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T) { return; }
    throw new InvalidOperationException("Expected " + typeof(T).Name);
}
static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
internal sealed record ChunkResult(float[] Samples, bool Finished);
