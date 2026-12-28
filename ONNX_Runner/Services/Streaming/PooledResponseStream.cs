using System.Buffers;

namespace ONNX_Runner.Services.Streaming;

/// <summary>Request-owned, seekable staging buffer for complete encoded responses.</summary>
internal sealed class PooledResponseStream(ArrayPool<byte>? pool = null) : Stream
{
    private const int InitialCapacity = 64 * 1024;
    private readonly ArrayPool<byte> _pool = pool ?? ArrayPool<byte>.Shared;
    private byte[]? _buffer;
    private int _length, _position;
    private bool _disposed;

    public override bool CanRead => !_disposed;
    public override bool CanSeek => !_disposed;
    public override bool CanWrite => !_disposed;
    public override long Length { get { EnsureOpen(); return _length; } }

    public override long Position
    {
        get { EnsureOpen(); return _position; }
        set
        {
            EnsureOpen();
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, int.MaxValue);
            _position = (int)value;
        }
    }

    /// <summary>Borrow only after encoding completes; the owner must stay alive until the reader finishes.</summary>
    internal ReadOnlyMemory<byte> WrittenMemory
    {
        get { EnsureOpen(); return _buffer.AsMemory(0, _length); }
    }

    /// <summary>Transfers an exact, independent result to callers that outlive the staging buffer.</summary>
    internal byte[] ToArray() => WrittenMemory.Span.ToArray();

    public override void Flush() => EnsureOpen();

    public override long Seek(long offset, SeekOrigin origin)
    {
        EnsureOpen();
        long basis = origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => _position,
            SeekOrigin.End => _length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        long position = checked(basis + offset);
        if (position < 0) throw new IOException("Cannot seek before the beginning of the response.");
        Position = position;
        return position;
    }

    public override void SetLength(long value)
    {
        EnsureOpen();
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, Array.MaxLength);
        int length = (int)value;
        EnsureCapacity(length);
        if (length > _length) _buffer.AsSpan(_length, length - _length).Clear();
        _length = length;
        _position = Math.Min(_position, _length);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> destination)
    {
        EnsureOpen();
        int count = Math.Min(destination.Length, Math.Max(0, _length - _position));
        if (count == 0) return 0;
        _buffer.AsSpan(_position, count).CopyTo(destination);
        _position += count;
        return count;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        Write(buffer.AsSpan(offset, count));
    }

    public override void Write(ReadOnlySpan<byte> source)
    {
        EnsureOpen();
        int end = checked(_position + source.Length);
        EnsureCapacity(end);
        // A seek or length change must never expose bytes left by a previous renter.
        if (_position > _length) _buffer.AsSpan(_length, _position - _length).Clear();
        source.CopyTo(_buffer.AsSpan(_position, source.Length));
        _position = end;
        _length = Math.Max(_length, end);
    }

    public override void WriteByte(byte value)
    {
        Span<byte> single = stackalloc byte[1];
        single[0] = value;
        Write(single);
    }

    private void EnsureCapacity(int required)
    {
        int capacity = _buffer?.Length ?? 0;
        if (required <= capacity) return;
        if (required > Array.MaxLength) throw new IOException("Buffered response is too large.");
        int next = (int)Math.Max(required, Math.Min(Array.MaxLength, Math.Max(InitialCapacity, 2L * capacity)));
        byte[] replacement = _pool.Rent(next);
        if (_buffer != null)
        {
            _buffer.AsSpan(0, _length).CopyTo(replacement);
            _pool.Return(_buffer);
        }
        _buffer = replacement;
    }

    private void EnsureOpen() => ObjectDisposedException.ThrowIf(_disposed, this);

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            if (_buffer != null) _pool.Return(_buffer);
            _buffer = null;
        }
        base.Dispose(disposing);
    }
}
