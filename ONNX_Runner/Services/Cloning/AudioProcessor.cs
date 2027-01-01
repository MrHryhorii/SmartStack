using ONNX_Runner.Services.Audio;
using ONNX_Runner.Services.Audio.Levels;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NAudio.Dsp;
using ONNX_Runner.Models.Inference;
using System.Buffers;
using System.Numerics; // REQUIRED FOR SIMD (Hardware Acceleration)
using System.Runtime.InteropServices; // REQUIRED FOR MemoryMarshal (fast flat access to rectangular arrays)

namespace ONNX_Runner.Services.Cloning;

/// <summary>
/// High-performance audio processing engine.
/// Handles I/O operations, format normalization, and heavy DSP tasks like FFT and Spectrogram extraction.
/// Reuses pooled temporary buffers to reduce allocation pressure during processing.
/// </summary>
public class AudioProcessor
{
    private const float OpenVoiceMagnitudeEpsilon = 1e-6f;

    private readonly int _fftSize;
    private readonly int _hopSize;
    private readonly int _reflectPadding;
    private readonly float _scaledMagnitudeEpsilon;

    // OpenVoice uses torch.hann_window(periodic: true), so the denominator is N rather than N - 1.
    private readonly float[] _hanningWindow;

    /// <summary>Validates OpenVoice FFT/hop dimensions and prepares its window and magnitude scaling.</summary>
    public AudioProcessor(ToneConfig toneConfig)
    {
        _fftSize = toneConfig.Data.FilterLength;
        _hopSize = toneConfig.Data.HopLength;

        if (_fftSize <= 0 || (_fftSize & (_fftSize - 1)) != 0)
            throw new ArgumentException("OpenVoice FFT size must be a positive power of two.", nameof(toneConfig));

        if (_hopSize <= 0 || _hopSize > _fftSize)
            throw new ArgumentException("OpenVoice hop size must be between 1 and the FFT size.", nameof(toneConfig));

        _reflectPadding = (_fftSize - _hopSize) / 2;

        // NAudio scales the forward FFT by 1/N. Scale epsilon by 1/N^2 so multiplying
        // the final magnitude by N remains equivalent to OpenVoice's unnormalized STFT.
        _scaledMagnitudeEpsilon = OpenVoiceMagnitudeEpsilon / (_fftSize * (float)_fftSize);

        _hanningWindow = new float[_fftSize];
        for (int i = 0; i < _fftSize; i++)
        {
            _hanningWindow[i] = 0.5f * (1.0f - MathF.Cos(2.0f * MathF.PI * i / _fftSize));
        }
    }

    /// <summary>
/// Reads WAV audio as mono PCM and resamples it to the requested rate.
/// The caller owns the returned Buffer and must return it to ArrayPool&lt;float&gt;.Shared.
/// </summary>
    public (float[] Buffer, int Length) LoadAndNormalizeWav(string path, int targetSampleRate)
    {
        using var reader = new AudioFileReader(path);
        ISampleProvider provider = reader;

        if (reader.WaveFormat.Channels == 2)
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("      [INFO] Stereo file detected. Downmixing to mono (50% L / 50% R)...");
            Console.ResetColor();
            provider = new StereoToMonoSampleProvider(provider)
            {
                LeftVolume = 0.5f,
                RightVolume = 0.5f
            };
        }
        else if (reader.WaveFormat.Channels > 2)
        {
            provider = provider.ToMono();
        }

        int sourceRate = provider.WaveFormat.SampleRate;
        int initialSize = checked(sourceRate * 30);
        float[] sourceBuffer = ArrayPool<float>.Shared.Rent(initialSize);
        int totalRead = 0;
        Span<float> nextSample = stackalloc float[1];

        try
        {
            while (true)
            {
                if (totalRead == sourceBuffer.Length)
                {
                    // Confirm there is another sample before growing an exactly full buffer.
                    if (provider.Read(nextSample) <= 0) break;
                    int newSize = checked(sourceBuffer.Length * 2);
                    float[] grown = ArrayPool<float>.Shared.Rent(newSize);
                    sourceBuffer.AsSpan(0, totalRead).CopyTo(grown);
                    ArrayPool<float>.Shared.Return(sourceBuffer);
                    sourceBuffer = grown;
                    sourceBuffer[totalRead++] = nextSample[0];
                }

                // Decode directly into the retained PCM buffer, keeping provider reads bounded.
                int available = Math.Min(sourceRate, sourceBuffer.Length - totalRead);
                int read = provider.Read(sourceBuffer.AsSpan(totalRead, available));
                if (read <= 0) break;
                totalRead += read;
            }
        }
        catch
        {
            ArrayPool<float>.Shared.Return(sourceBuffer);
            throw;
        }

        if (sourceRate == targetSampleRate)
        {
            return (sourceBuffer, totalRead);
        }

        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine($"      [INFO] Resampling from {sourceRate}Hz to {targetSampleRate}Hz...");
        Console.ResetColor();

        try
        {
            var resampler = new AudioResampler(sourceRate, targetSampleRate);
            return resampler.Resample(sourceBuffer.AsSpan(0, totalRead));
        }
        finally
        {
            ArrayPool<float>.Shared.Return(sourceBuffer);
        }
    }

    /// <summary>
    /// Normalizes an audio buffer to target integrated loudness (LUFS, ITU-R BS.1770-4) in place,
    /// applying VolumeShifter's soft-knee limiter to prevent peak clipping.
    /// Used for reference audio to ensure consistent tone embeddings during voice cloning.
    /// Runs exclusively during fingerprint creation (startup/cache miss), never per synthesis request.
    /// </summary>
    public void NormalizeLufs(Span<float> buffer, int sampleRate, float targetLufs = -23f)
    {
        if (buffer.Length == 0) return;

        double measured = LufsMeter.MeasureIntegratedLoudness(buffer, sampleRate);
        float gain = LufsMeter.GainForTarget(measured, targetLufs);
        VolumeShifter.ApplyVolume(buffer, gain);
    }

    /// <summary>
    /// Extracts the OpenVoice-compatible linear magnitude spectrogram in [frames, bins] layout.
    /// The waveform is reflect-padded before STFT, matching OpenVoice spectrogram_torch(center: false).
    /// </summary>
    public float[,] GetMagnitudeSpectrogram(ReadOnlySpan<float> samples)
    {
        float[]? padded = RentReflectPadded(samples, out int paddedLength);
        if (padded == null) return new float[0, 0];

        try
        {
            int numFrames = GetFrameCount(paddedLength);
            if (numFrames <= 0) return new float[0, 0];

            int bins = (_fftSize / 2) + 1;
            var spectrogram = new float[numFrames, bins];
            int tensorSize = checked(numFrames * bins);

            // Rectangular arrays are contiguous in row-major order.
            System.Diagnostics.Debug.Assert(tensorSize == spectrogram.Length,
                "Spectrogram element count must match frames * bins.");

            Span<float> destination = MemoryMarshal.CreateSpan(ref spectrogram[0, 0], tensorSize);
            FillExtractorSpectrogram(padded, destination, numFrames, bins);

            return spectrogram;
        }
        finally
        {
            ArrayPool<float>.Shared.Return(padded);
        }
    }

    /// <summary>
    /// Produces the extractor's contiguous [frames, bins] data without allocating a rectangular array.
    /// The caller returns Buffer to the shared pool; an empty spectrum has no buffer.
    /// </summary>
    internal (float[]? Buffer, int Frames, int Bins) GetExtractorSpectrogram(ReadOnlySpan<float> samples)
    {
        float[]? padded = RentReflectPadded(samples, out int paddedLength);
        if (padded == null) return (null, 0, 0);

        try
        {
            int numFrames = GetFrameCount(paddedLength);
            if (numFrames <= 0) return (null, 0, 0);

            int bins = (_fftSize / 2) + 1;
            int tensorSize = checked(numFrames * bins);
            float[] spectrogram = ArrayPool<float>.Shared.Rent(tensorSize);
            try
            {
                FillExtractorSpectrogram(padded, spectrogram.AsSpan(0, tensorSize), numFrames, bins);
                return (spectrogram, numFrames, bins);
            }
            catch
            {
                ArrayPool<float>.Shared.Return(spectrogram);
                throw;
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(padded);
        }
    }

    private void FillExtractorSpectrogram(float[] padded, Span<float> destination, int numFrames, int bins)
    {
        var complex = new NAudio.Dsp.Complex[_fftSize];
        int fftPower = (int)Math.Log2(_fftSize);
        int vectorSize = Vector<float>.Count;

        for (int frameIndex = 0; frameIndex < numFrames; frameIndex++)
        {
            ReadOnlySpan<float> frame = padded.AsSpan(frameIndex * _hopSize, _fftSize);
            FillWindowedFrame(frame, complex, vectorSize);
            FastFourierTransform.FFT(true, fftPower, complex);

            int rowOffset = frameIndex * bins;
            for (int bin = 0; bin < bins; bin++)
            {
                destination[rowOffset + bin] = GetOpenVoiceMagnitude(complex[bin]);
            }
        }
    }

    /// <summary>
    /// Runtime OpenVoice path. Produces the same spectrogram directly in [bins, frames] layout
    /// required by the Tone Color Converter. The caller owns the returned pooled buffer.
    /// </summary>
    public (float[]? Buffer, int Frames, int Bins) GetColorizerSpectrogram(ReadOnlySpan<float> samples)
    {
        float[]? padded = RentReflectPadded(samples, out int paddedLength);
        if (padded == null) return (null, 0, 0);

        int numFrames = GetFrameCount(paddedLength);
        if (numFrames <= 0)
        {
            ArrayPool<float>.Shared.Return(padded);
            return (null, 0, 0);
        }

        int bins = (_fftSize / 2) + 1;
        int tensorSize = checked(numFrames * bins);
        float[] spectrogram = ArrayPool<float>.Shared.Rent(tensorSize);
        NAudio.Dsp.Complex[] complex = ArrayPool<NAudio.Dsp.Complex>.Shared.Rent(_fftSize);

        try
        {
            Span<float> destination = spectrogram.AsSpan(0, tensorSize);
            int fftPower = (int)Math.Log2(_fftSize);
            int vectorSize = Vector<float>.Count;

            for (int frameIndex = 0; frameIndex < numFrames; frameIndex++)
            {
                ReadOnlySpan<float> frame = padded.AsSpan(frameIndex * _hopSize, _fftSize);
                FillWindowedFrame(frame, complex, vectorSize);
                FastFourierTransform.FFT(true, fftPower, complex);

                // The converter consumes [1, bins, frames], so write directly in transposed layout.
                for (int bin = 0; bin < bins; bin++)
                {
                    destination[(bin * numFrames) + frameIndex] = GetOpenVoiceMagnitude(complex[bin]);
                }
            }

            return (spectrogram, numFrames, bins);
        }
        catch
        {
            ArrayPool<float>.Shared.Return(spectrogram);
            throw;
        }
        finally
        {
            ArrayPool<NAudio.Dsp.Complex>.Shared.Return(complex);
            ArrayPool<float>.Shared.Return(padded);
        }
    }

    // OpenVoice pads by (n_fft - hop_size) / 2 on both sides with reflect mode.
    private float[]? RentReflectPadded(ReadOnlySpan<float> samples, out int paddedLength)
    {
        paddedLength = 0;

        // Reflect padding excludes the edge sample and therefore requires input longer than the pad.
        if (samples.Length <= _reflectPadding) return null;

        paddedLength = checked(samples.Length + (_reflectPadding * 2));
        float[] padded = ArrayPool<float>.Shared.Rent(paddedLength);
        Span<float> destination = padded.AsSpan(0, paddedLength);

        samples.CopyTo(destination.Slice(_reflectPadding, samples.Length));

        for (int i = 0; i < _reflectPadding; i++)
        {
            destination[_reflectPadding - 1 - i] = samples[i + 1];
            destination[_reflectPadding + samples.Length + i] = samples[samples.Length - 2 - i];
        }

        return padded;
    }

    /// <summary>Returns the number of complete STFT frames in the padded signal.</summary>
    private int GetFrameCount(int paddedLength)
    {
        if (paddedLength < _fftSize) return 0;

        return ((paddedLength - _fftSize) / _hopSize) + 1;
    }

    /// <summary>Applies the analysis window and fills a real-valued FFT frame, using vectors where possible.</summary>
    private void FillWindowedFrame(
        ReadOnlySpan<float> frame,
        Span<NAudio.Dsp.Complex> complex,
        int vectorSize)
    {
        int i = 0;

        for (; i <= _fftSize - vectorSize; i += vectorSize)
        {
            var frameVector = new Vector<float>(frame.Slice(i));
            var windowVector = new Vector<float>(_hanningWindow, i);
            var windowed = frameVector * windowVector;

            for (int lane = 0; lane < vectorSize; lane++)
            {
                complex[i + lane].X = windowed[lane];
                complex[i + lane].Y = 0f;
            }
        }

        for (; i < _fftSize; i++)
        {
            complex[i].X = frame[i] * _hanningWindow[i];
            complex[i].Y = 0f;
        }
    }

    /// <summary>Converts an FFT bin to the magnitude convention expected by OpenVoice.</summary>
    private float GetOpenVoiceMagnitude(NAudio.Dsp.Complex value)
    {
        float power = (value.X * value.X) + (value.Y * value.Y) + _scaledMagnitudeEpsilon;
        return MathF.Sqrt(power) * _fftSize;
    }
}
