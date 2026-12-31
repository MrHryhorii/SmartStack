// Adapted from NWaves RobotEffect / OverlapAddFilter, Copyright (c) 2017 Tim.
// Original MIT notice: THIRD_PARTY_LICENSES/NWaves-MIT.txt.
using BitOperations = System.Numerics.BitOperations;
using ONNX_Runner.Services.Audio;
using NAudio.Dsp;

namespace ONNX_Runner.Services.Audio.Effects;

/// <summary>Full-wet zero-phase overlap-add robotization using NAudio's reusable real FFT.</summary>
internal sealed class RobotSpectralCore
{
    private sealed record WindowData(float[] Samples, float Power);

    // RobotProcessor uses FFT orders 8 through 12 (8–192 kHz). Only read-only coefficients are shared.
    private const int FirstCachedOrder = 8;
    private static readonly WindowData?[] Windows = new WindowData?[5];

    private readonly int _hop, _size, _overlap;
    private readonly float _gain;
    private readonly float[] _window, _delay, _output, _saved, _time;
    private readonly Complex[] _spectrum;
    private readonly FftProcessor _fft;
    private int _inputOffset, _outputOffset;

    internal int LatencySamples => _size - 1;

    internal RobotSpectralCore(int hopSize, int fftSize)
    {
        if (fftSize < 2 || (fftSize & (fftSize - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(fftSize));
        if (hopSize < 1 || hopSize > fftSize)
            throw new ArgumentOutOfRangeException(nameof(hopSize));
        _hop = hopSize;
        _size = fftSize;
        _overlap = fftSize - hopSize;
        _fft = new FftProcessor(fftSize);
        WindowData window = GetWindow(fftSize);
        _window = window.Samples;
        _delay = new float[fftSize];
        _output = new float[fftSize];
        _saved = new float[_overlap];
        _time = new float[fftSize];
        _spectrum = new Complex[fftSize / 2 + 1];
        float gain = 1 / (fftSize * window.Power / hopSize);
        gain *= (float)Math.PI;
        // NAudio scales its forward transform by 1/N; NWaves leaves both transforms unscaled.
        _gain = gain * fftSize;
        _inputOffset = _overlap;
    }

    private static WindowData GetWindow(int fftSize)
    {
        int index = BitOperations.Log2((uint)fftSize) - FirstCachedOrder;
        if ((uint)index >= (uint)Windows.Length) return CreateWindow(fftSize);

        WindowData? cached = Volatile.Read(ref Windows[index]);
        if (cached != null) return cached;

        // A concurrent miss may calculate a second window; publish only one complete immutable entry.
        var created = CreateWindow(fftSize);
        return Interlocked.CompareExchange(ref Windows[index], created, null) ?? created;
    }

    private static WindowData CreateWindow(int fftSize)
    {
        var samples = new float[fftSize];
        double step = 2 * Math.PI / (fftSize - 1);
        for (int i = 0; i < fftSize; i++)
            samples[i] = (float)(.5 * (1 - Math.Cos(i * step)));
        return new WindowData(samples, samples.Select(w => w * w).Sum());
    }

    internal float Process(float sample)
    {
        _delay[_inputOffset++] = sample;
        if (_inputOffset == _size) ProcessFrame();
        return _output[_outputOffset++];
    }

    private void ProcessFrame()
    {
        for (int i = 0; i < _size; i++) _time[i] = _delay[i] * _window[i];
        _fft.RealForward(_time, _spectrum);
        for (int i = 0; i < _spectrum.Length; i++)
        {
            float re = _spectrum[i].X, im = _spectrum[i].Y;
            _spectrum[i] = new Complex { X = (float)Math.Sqrt(re * re + im * im), Y = 0 };
        }
        _fft.RealInverse(_spectrum, _time);
        for (int i = 0; i < _size; i++) _output[i] = _time[i] * _window[i];
        for (int i = 0; i < _overlap; i++) _output[i] += _saved[i];
        _output.AsSpan(_hop, _overlap).CopyTo(_saved);
        for (int i = 0; i < _hop; i++) _output[i] *= _gain;
        _delay.AsSpan(_hop, _overlap).CopyTo(_delay);
        _inputOffset = _overlap;
        _outputOffset = 0;
    }
}
