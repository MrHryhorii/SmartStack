using ONNX_Runner.Services.Audio.Encoding;
using ONNX_Runner.Services.Audio;
using ONNX_Runner.Services.Audio.Levels;
using System.Buffers;
using NAudio.Dsp;

namespace ONNX_Runner.Services.Synthesis;

/// <summary>Request-local output conversion shared by speech, pauses, and spatial tails.</summary>
internal sealed class AudioOutputResampler : IDisposable
{
    private const int BlocksPerSecond = 100;
    private readonly AudioResampler _resampler;
    private readonly int _blockLength;
    private float[]? _output;

    /// <summary>Creates request-local resampling state and rents a fixed-size output block.</summary>
    internal AudioOutputResampler(int sourceRate, int targetRate)
    {
        _resampler = new AudioResampler(sourceRate, targetRate);
        _blockLength = Math.Max(1, targetRate / BlocksPerSecond);
        _output = ArrayPool<float>.Shared.Rent(_blockLength);
    }

    /// <summary>Filters input in place when needed, then writes converted blocks while retaining resampler history.</summary>
    internal void Write(Span<float> samples, AudioStreamManager manager, BiQuadFilter? filter,
        VolumeShifter? volume = null)
    {
        ObjectDisposedException.ThrowIf(_output == null, this);
        if (samples.IsEmpty) return;
        // Cloning cleanup is defined at the DSP rate, before the output rate changes.
        if (filter != null)
        {
            if (samples.Length == 1) samples[0] = filter.Transform(samples[0]);
            else filter.Transform(samples, samples);
        }
        Span<float> output = _output.AsSpan(0, _blockLength);
        while (!samples.IsEmpty)
        {
            var (Consumed, Written) = _resampler.Process(samples, output);
            WriteConverted(output[..Written], manager, volume);
            samples = samples[Consumed..];
        }
    }

    /// <summary>Drains the final partial output before the audio encoder is finalized.</summary>
    internal void Complete(AudioStreamManager manager, VolumeShifter? volume = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_output == null, this);
        Span<float> output = _output.AsSpan(0, _blockLength);
        int written;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            written = _resampler.Complete(output);
            WriteConverted(output[..written], manager, volume);
        } while (written == _blockLength);
    }

    /// <summary>Protects converted samples, including the final partial block, before encoding.</summary>
    private static void WriteConverted(Span<float> samples, AudioStreamManager manager, VolumeShifter? volume)
    {
        if (samples.IsEmpty) return;
        int written = volume?.Process(samples) ?? samples.Length;
        manager.WriteChunk(samples[..written]);
    }

    /// <summary>Returns the rented output block once; the audio stream manager remains caller-owned.</summary>
    public void Dispose()
    {
        if (_output == null)
        {
            return;
        }
        ArrayPool<float>.Shared.Return(_output);
        _output = null;
    }
}
