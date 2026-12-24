using System.Buffers;
using ONNX_Runner.Services.Infrastructure;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using ONNX_Runner.Services.Audio;
using ONNX_Runner.Services.Cloning;

namespace ONNX_Runner.Services.Synthesis;

/// <summary>A PCM chunk whose receiver returns Buffer to ArrayPool, preserving its emitted sentence context.</summary>
internal readonly record struct AudioChunk(float[] Buffer, int Length, bool IsSentenceFinished);

/// <summary>Prepares cloning inputs in order and returns converted chunks in the same order.</summary>
internal sealed class VoiceCloningPipeline(
    VoiceCloningGate gate,
    AudioProcessor processor,
    AudioResampler? resampler,
    ComputeExecutors.RequestScope execution,
    Func<float[], int, int, (float[] Buffer, int Length)> convert)
{
    public IAsyncEnumerable<AudioChunk> ProcessAsync(IAsyncEnumerable<AudioChunk> source, bool parallel,
        CancellationToken cancellationToken)
        => parallel && gate.Capacity > 1
            ? ParallelAsync(source, cancellationToken)
            : SequentialAsync(source, cancellationToken);

    private async IAsyncEnumerable<AudioChunk> SequentialAsync(IAsyncEnumerable<AudioChunk> source,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var chunk in source.WithCancellation(cancellationToken))
        {
            var input = Prepare(chunk);
            AudioChunk result;
            if (input.Frames == 0)
            {
                result = input.Audio;
            }
            else
            {
                try
                {
                    using var lease = await gate.EnterAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    result = Convert(input);
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(input.Buffer);
                }
            }

            yield return result;
        }
    }

    private async IAsyncEnumerable<AudioChunk> ParallelAsync(IAsyncEnumerable<AudioChunk> source,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken token = stop.Token;
        // Include completed results awaiting earlier chunks in the same bounded window.
        int capacity = gate.Capacity;
        using var window = new SemaphoreSlim(capacity, capacity);
        var output = Channel.CreateBounded<Task<AudioChunk>>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            SingleWriter = true
        });
        Task producer = execution.ParallelClone.StartNew(() => ProduceAsync(source, output.Writer, window, token)).Unwrap();
        try
        {
            await foreach (var work in output.Reader.ReadAllAsync(token))
            {
                // Await the native call itself; cancellation must never detach its buffers.
                var result = await work.ConfigureAwait(false);
                if (token.IsCancellationRequested)
                {
                    ArrayPool<float>.Shared.Return(result.Buffer);
                    token.ThrowIfCancellationRequested();
                }

                yield return result;
                window.Release();
            }
        }
        finally
        {
            stop.Cancel();
            await producer.ConfigureAwait(false);
            while (output.Reader.TryRead(out var pending)) await DiscardAsync(pending);
        }
    }

    private async Task ProduceAsync(IAsyncEnumerable<AudioChunk> source, ChannelWriter<Task<AudioChunk>> output,
        SemaphoreSlim window, CancellationToken token)
    {
        try
        {
            await foreach (var chunk in source.WithCancellation(token))
            {
                bool ownsRaw = true;
                Task<AudioChunk>? work = null;
                try
                {
                    await window.WaitAsync(token);
                    ownsRaw = false; // Prepare consumes the raw chunk even when it throws.
                    var input = Prepare(chunk);
                    work = await ScheduleAsync(input, token);
                    await output.WriteAsync(work, token);
                    work = null;
                }
                finally
                {
                    if (ownsRaw) ArrayPool<float>.Shared.Return(chunk.Buffer);
                    if (work != null) await DiscardAsync(work);
                }
            }

            output.TryComplete();
        }
        catch (Exception error)
        {
            output.TryComplete(error);
        }
    }

    // Consumes the prepared buffer on every path, including canceled admission.
    private async ValueTask<Task<AudioChunk>> ScheduleAsync(PreparedChunk input, CancellationToken token)
    {
        if (input.Frames == 0) return Task.FromResult(input.Audio);

        VoiceCloningGate.Lease? lease = null;
        try
        {
            // Each request has at most one outstanding wait in the global FIFO.
            lease = await gate.EnterAsync(token);
            token.ThrowIfCancellationRequested();
            var heldLease = lease;
            Task<AudioChunk> work = execution.ParallelClone.StartNew(() =>
            {
                using (heldLease)
                {
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        return Convert(input);
                    }
                    finally
                    {
                        ArrayPool<float>.Shared.Return(input.Buffer);
                    }
                }
            }, CancellationToken.None);
            lease = null;
            return work;
        }
        catch
        {
            ArrayPool<float>.Shared.Return(input.Buffer);
            throw;
        }
        finally
        {
            lease?.Dispose();
        }
    }

    private PreparedChunk Prepare(AudioChunk chunk)
    {
        float[] buffer = chunk.Buffer;
        float[]? resampled = null;
        int length = chunk.Length;
        bool retainPcm = false;
        try
        {
            if (resampler != null)
            {
                var result = resampler.Resample(buffer.AsSpan(0, length));
                resampled = buffer = result.Buffer;
                length = result.Length;
            }

            var spectrum = processor.GetColorizerSpectrogram(buffer.AsSpan(0, length));
            if (spectrum.Buffer != null)
                return new PreparedChunk(spectrum.Buffer, length, spectrum.Frames, spectrum.Bins, chunk.IsSentenceFinished);

            retainPcm = true;
            return new PreparedChunk(buffer, length, 0, 0, chunk.IsSentenceFinished);
        }
        finally
        {
            if (!retainPcm || resampled != null) ArrayPool<float>.Shared.Return(chunk.Buffer);
            if (!retainPcm && resampled != null) ArrayPool<float>.Shared.Return(resampled);
        }
    }

    private AudioChunk Convert(PreparedChunk input)
    {
        var result = convert(input.Buffer, input.Frames, input.Bins);
        return new AudioChunk(result.Buffer, result.Length, input.IsSentenceFinished);
    }

    private static async Task DiscardAsync(Task<AudioChunk> work)
    {
        try
        {
            var result = await work.ConfigureAwait(false);
            ArrayPool<float>.Shared.Return(result.Buffer);
        }
        catch
        {
            // Cleanup observes every job; the ordered reader retains the request failure.
        }
    }

    private readonly record struct PreparedChunk(float[] Buffer, int Length, int Frames, int Bins, bool IsSentenceFinished)
    {
        public AudioChunk Audio => new(Buffer, Length, IsSentenceFinished);
    }
}
