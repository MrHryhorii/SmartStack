namespace ONNX_Runner.Services.Infrastructure;

/// <summary>
/// Owns independent lanes for synchronous audio work. Admission still belongs to the
/// request and inference gates; these schedulers only keep blocking work off the HTTP pool.
/// </summary>
public sealed class ComputeExecutors : IDisposable, IAsyncDisposable
{
    private readonly object _sync = new();
    private readonly DedicatedWorkScheduler _producer;
    private readonly DedicatedWorkScheduler _dsp;
    private readonly DedicatedWorkScheduler _phonemize;
    private readonly DedicatedWorkScheduler? _parallelClone;
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _active;
    private Task? _shutdown;

    public ComputeExecutors(int synthesisSlots, int phonemizeSlots, int parallelCloneSlots = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(synthesisSlots);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(phonemizeSlots);
        ArgumentOutOfRangeException.ThrowIfNegative(parallelCloneSlots);
        _producer = new("Piper", synthesisSlots);
        _dsp = new("DSP", synthesisSlots);
        _phonemize = new("Phonemize", phonemizeSlots);
        if (parallelCloneSlots > 1)
            _parallelClone = new("OpenVoice", parallelCloneSlots);
    }

    // This scope tracks ownership during shutdown, not request admission.
    internal RequestScope Enter()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_shutdown != null, this);
            _active++;
            return new RequestScope(this);
        }
    }

    private void Leave()
    {
        lock (_sync)
        {
            if (--_active == 0 && _shutdown != null)
                _drained.TrySetResult();
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_active == 0) _drained.TrySetResult();
            _shutdown ??= StopAsync();
            return new ValueTask(_shutdown);
        }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private async Task StopAsync()
    {
        // Active async pipelines must be able to schedule their remaining continuations.
        await _drained.Task.ConfigureAwait(false);
        await Task.WhenAll(
            _producer.StopAsync(),
            _dsp.StopAsync(),
            _phonemize.StopAsync(),
            _parallelClone?.StopAsync() ?? Task.CompletedTask).ConfigureAwait(false);
    }

    internal sealed class RequestScope(ComputeExecutors owner) : IDisposable
    {
        private ComputeExecutors? _owner = owner;
        private ComputeExecutors Owner => _owner ?? throw new ObjectDisposedException(nameof(RequestScope));

        internal TaskFactory Producer => Owner._producer.Factory;
        internal TaskFactory Dsp => Owner._dsp.Factory;
        internal TaskFactory Phonemize => Owner._phonemize.Factory;
        internal TaskFactory ParallelClone => Owner._parallelClone?.Factory
            ?? throw new InvalidOperationException("Parallel cloning is not enabled.");

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Leave();
    }
}

/// <summary>Runs tasks and their captured continuations on lazily created, reusable workers.</summary>
internal sealed class DedicatedWorkScheduler : TaskScheduler
{
    private readonly object _sync = new();
    private readonly string _name;
    private readonly int _capacity;
    private readonly Queue<Task> _ready = new();
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _workers;
    private int _busy;
    private bool _stopping;

    internal DedicatedWorkScheduler(string name, int capacity)
    {
        _name = name;
        _capacity = capacity;
        Factory = new TaskFactory(CancellationToken.None, TaskCreationOptions.DenyChildAttach,
            TaskContinuationOptions.None, this);
    }

    internal TaskFactory Factory { get; }
    public override int MaximumConcurrencyLevel => _capacity;

    protected override void QueueTask(Task task)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            if (_workers < _capacity && _busy + _ready.Count >= _workers)
            {
                var thread = new Thread(Work)
                {
                    IsBackground = true,
                    Name = $"Tsubaki {_name} {_workers + 1}"
                };
                _workers++;
                try
                {
                    // Tasks flow their own execution context. Idle workers must not retain
                    // the first HTTP request that happened to create them.
                    thread.UnsafeStart();
                }
                catch
                {
                    _workers--;
                    throw;
                }
            }
            _ready.Enqueue(task);
            Monitor.Pulse(_sync);
        }
    }

    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

    protected override IEnumerable<Task> GetScheduledTasks()
    {
        lock (_sync) return _ready.ToArray();
    }

    internal Task StopAsync()
    {
        lock (_sync)
        {
            _stopping = true;
            Monitor.PulseAll(_sync);
            if (_workers == 0) _stopped.TrySetResult();
            return _stopped.Task;
        }
    }

    private void Work()
    {
        try
        {
            while (true)
            {
                Task task;
                lock (_sync)
                {
                    while (_ready.Count == 0 && !_stopping)
                        Monitor.Wait(_sync);
                    if (_ready.Count == 0) return;

                    task = _ready.Dequeue();
                    _busy++;
                }
                try
                {
                    TryExecuteTask(task);
                }
                finally
                {
                    lock (_sync) _busy--;
                }
            }
        }
        finally
        {
            lock (_sync)
            {
                if (--_workers == 0 && _stopping)
                    _stopped.TrySetResult();
            }
        }
    }
}
