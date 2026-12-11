namespace ONNX_Runner.Services.Cloning;

/// <summary>Shares cloning slots in arrival order without blocking threads while requests wait.</summary>
internal sealed class VoiceCloningGate(int capacity) : IDisposable
{
    private readonly object _sync = new();
    private readonly LinkedList<Waiter> _waiting = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _active;
    private bool _closed;

    public int Capacity { get; } = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));

    public ValueTask<Lease> EnterAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (_active < Capacity)
            {
                _active++;
                return ValueTask.FromResult(new Lease(this));
            }

            var waiter = new Waiter(this);
            waiter.Node = _waiting.AddLast(waiter);
            return WaitAsync(waiter, cancellationToken);
        }
    }

    private static async ValueTask<Lease> WaitAsync(Waiter waiter, CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.UnsafeRegister(static (state, token) =>
        {
            var pending = (Waiter)state!;
            pending.Owner.Cancel(pending, token);
        }, waiter);
        return await waiter.Completion.Task.ConfigureAwait(false);
    }

    private void Cancel(Waiter waiter, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (waiter.Node?.List == null) return;
            _waiting.Remove(waiter.Node);
            waiter.Completion.SetCanceled(cancellationToken);
        }
    }

    private void Release()
    {
        lock (_sync)
        {
            if (_waiting.First is { } next)
            {
                _waiting.RemoveFirst();
                next.Value.Completion.SetResult(new Lease(this));
                return;
            }

            _active--;
            if (_closed && _active == 0) _drained.TrySetResult();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _closed = true;
            foreach (var waiter in _waiting)
                waiter.Completion.SetException(new ObjectDisposedException(nameof(VoiceCloningGate)));
            _waiting.Clear();
            if (_active == 0) _drained.TrySetResult();
        }

        // Native inference retains its lease until Run and all input access have finished.
        _drained.Task.GetAwaiter().GetResult();
    }

    internal sealed class Lease(VoiceCloningGate owner) : IDisposable
    {
        private VoiceCloningGate? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
    }

    private sealed class Waiter(VoiceCloningGate owner)
    {
        public VoiceCloningGate Owner { get; } = owner;
        public TaskCompletionSource<Lease> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LinkedListNode<Waiter>? Node { get; set; }
    }
}
