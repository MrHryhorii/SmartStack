using ONNX_Runner.Services.Infrastructure;

int checks = 0, failures = 0;

await Check("All work lanes and captured continuations use independent non-pool workers", async () =>
{
    using var executors = new ComputeExecutors(2, 1, 3);
    using var scope = executors.Enter();
    var factories = new[] { scope.Producer, scope.Dsp, scope.Phonemize, scope.ParallelClone };
    var names = await Task.WhenAll(factories.Select(factory => factory.StartNew(async () =>
    {
        Require(!Thread.CurrentThread.IsThreadPoolThread && TaskScheduler.Current == factory.Scheduler,
            "Work escaped to the shared pool.");
        await Task.Delay(10);
        Require(!Thread.CurrentThread.IsThreadPoolThread && TaskScheduler.Current == factory.Scheduler,
            "Continuation escaped to the shared pool.");
        return Thread.CurrentThread.Name!;
    }).Unwrap()));
    Require(names.Select(name => name.Split(' ')[1]).Distinct().Count() == 4, "Lanes shared workers.");
    Require(factories.Select(f => f.Scheduler!.MaximumConcurrencyLevel).SequenceEqual([2, 2, 1, 3]),
        "Worker capacity differs from admission capacity.");
});

await Check("Request context flows per task without leaking into later requests", async () =>
{
    using var executors = new ComputeExecutors(1, 1);
    using var scope = executors.Enter();
    var request = new AsyncLocal<string?>();
    request.Value = "first";
    int worker = await scope.Dsp.StartNew(async () =>
    {
        Require(request.Value == "first", "The request context was lost on dispatch.");
        await Task.Delay(10);
        Require(request.Value == "first", "The request context was lost on continuation.");
        return Environment.CurrentManagedThreadId;
    }).Unwrap();
    request.Value = "second";
    await scope.Dsp.StartNew(() =>
    {
        Require(Environment.CurrentManagedThreadId == worker, "The executor did not reuse its worker.");
        Require(request.Value == "second", "A different request inherited the previous request context.");
    });
    request.Value = null;
    Require(await scope.Dsp.StartNew(() => request.Value) == null, "An empty context retained a previous request.");
});

await Check("Blocking synthesis, DSP and cloning cannot consume the phoneme or HTTP worker", async () =>
{
    using var executors = new ComputeExecutors(1, 1, 2);
    using var scope = executors.Enter();
    using var release = new ManualResetEventSlim();
    using var running = new CountdownEvent(4);
    var factories = new[] { scope.Producer, scope.Dsp, scope.ParallelClone, scope.ParallelClone };
    Task[] work = factories.Select(factory => factory.StartNew(() =>
    {
        running.Signal();
        Require(release.Wait(TimeSpan.FromSeconds(10)), "The blocking fixture timed out.");
    })).ToArray();
    try
    {
        Require(running.Wait(TimeSpan.FromSeconds(5)), "Not all isolated workers started.");
        Require(await scope.Phonemize.StartNew(() => 42).WaitAsync(TimeSpan.FromSeconds(2)) == 42,
            "Phoneme work waited for another lane.");
        Require(await Task.Run(() => 42).WaitAsync(TimeSpan.FromSeconds(2)) == 42,
            "HTTP continuation could not use the pool.");
    }
    finally
    {
        release.Set();
        await Task.WhenAll(work);
    }
});

await Check("Workers respect capacity, release on async waits and skip canceled queued work", async () =>
{
    using var executors = new ComputeExecutors(1, 1);
    using var scope = executors.Enter();
    using var release = new ManualResetEventSlim();
    using var started = new ManualResetEventSlim();
    using var canceled = new CancellationTokenSource();
    int invoked = 0;
    Task held = scope.Phonemize.StartNew(() =>
    {
        started.Set();
        Require(release.Wait(TimeSpan.FromSeconds(10)), "The capacity fixture timed out.");
    });
    Task queued = scope.Phonemize.StartNew(() => Interlocked.Increment(ref invoked), canceled.Token);
    try
    {
        Require(started.Wait(TimeSpan.FromSeconds(5)), "First worker did not start.");
        canceled.Cancel();
        Require(Volatile.Read(ref invoked) == 0 && !held.IsCompleted, "Work bypassed capacity.");
    }
    finally { release.Set(); }
    await held;
    await Throws<OperationCanceledException>(() => queued);
    Require(invoked == 0, "Canceled synchronous work was executed.");
    var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var waiting = scope.Phonemize.StartNew(async () =>
    {
        await resume.Task;
        Require(TaskScheduler.Current == scope.Phonemize.Scheduler, "Async continuation changed lane.");
    }).Unwrap();
    try
    {
        await scope.Phonemize.StartNew(() => { }).WaitAsync(TimeSpan.FromSeconds(2));
    }
    finally { resume.TrySetResult(); }
    await waiting;
});

await Check("Shutdown drains active requests and accepts their remaining continuations", async () =>
{
    var executors = new ComputeExecutors(1, 1, 2);
    var scope = executors.Enter();
    var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var work = scope.Dsp.StartNew(async () =>
    {
        await resume.Task;
        return await scope.Producer.StartNew(() => !Thread.CurrentThread.IsThreadPoolThread);
    }).Unwrap();
    Task shutdown = executors.DisposeAsync().AsTask();
    try
    {
        Require(!shutdown.IsCompleted, "Shutdown abandoned an active request.");
        await Throws<ObjectDisposedException>(() => Task.FromResult(executors.Enter()));
        resume.TrySetResult();
        Require(await work.WaitAsync(TimeSpan.FromSeconds(5)), "Shutdown rejected active request work.");
        Require(!shutdown.IsCompleted, "Shutdown lost the ownership scope.");
    }
    finally
    {
        resume.TrySetResult();
        scope.Dispose();
    }
    await shutdown.WaitAsync(TimeSpan.FromSeconds(5));
    await executors.DisposeAsync();
    executors.Dispose();
});

await Check("Native work remains owned until it actually returns, even after cancellation", async () =>
{
    using var executors = new ComputeExecutors(1, 1);
    using var scope = executors.Enter();
    using var stop = new CancellationTokenSource();
    using var release = new ManualResetEventSlim();
    using var started = new ManualResetEventSlim();
    var held = scope.Producer.StartNew(() =>
    {
        started.Set();
        Require(release.Wait(TimeSpan.FromSeconds(10)), "The native fixture timed out.");
        return 7;
    }, stop.Token);
    try
    {
        Require(started.Wait(TimeSpan.FromSeconds(5)), "Native work did not start.");
        stop.Cancel();
        Require(!held.IsCompleted, "Cancellation detached running native work.");
    }
    finally { release.Set(); }
    Require(await held == 7, "Running work lost its result.");
});

await Check("A work exception propagates without killing its worker; unused lanes shut down", async () =>
{
    using var executors = new ComputeExecutors(1, 1);
    using var scope = executors.Enter();
    await Throws<InvalidDataException>(() => scope.Dsp.StartNew(() => throw new InvalidDataException("Fixture")));
    Require(await scope.Dsp.StartNew(() => 1) == 1, "Failed work killed its scheduler.");
    await Throws<InvalidOperationException>(() => Task.FromResult(scope.ParallelClone));
});

Console.WriteLine($"{checks - failures}/{checks} compute executor checks passed.");
return failures == 0 ? 0 : 1;

async Task Check(string name, Func<Task> run)
{
    checks++;
    try
    {
        await run().WaitAsync(TimeSpan.FromSeconds(20));
        Console.WriteLine("PASS " + name);
    }
    catch (Exception error)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {name}: {error}");
    }
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static async Task Throws<T>(Func<Task> run) where T : Exception
{
    try { await run(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}
