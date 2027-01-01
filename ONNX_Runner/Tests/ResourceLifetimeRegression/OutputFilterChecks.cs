using System.Reflection;
using System.Runtime.InteropServices;
using NAudio.Dsp;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Services.Audio.Encoding;
using ONNX_Runner.Services.Audio.Levels;
using ONNX_Runner.Services.Synthesis;

internal static class OutputFilterChecks
{
    private delegate void OutputWrite(Span<float> samples, AudioStreamManager manager,
        AudioOutputResampler? resampler, BiQuadFilter? filter, VolumeShifter volume);

    private static readonly OutputWrite WriteOutput = typeof(AudioGenerationPipeline)
        .GetMethod("WriteOutput", BindingFlags.NonPublic | BindingFlags.Static)!
        .CreateDelegate<OutputWrite>();

    internal static void Run(Action<string, Action> check)
    {
        foreach (int rate in new[] { 8000, 16000, 22050, 48000, 192000 })
        foreach (float q in new[] { .577f, 2f })
        {
            check($"PCM encoder filtering matches scalar history at {rate} Hz, Q {q}", () =>
                VerifyEncoder(rate, q));

            foreach (int target in new[] { rate, rate == 48000 ? 22050 : 48000 })
            foreach (float volume in new[] { 1f, 2.5f })
                check($"Output filter matches scalar history at {rate}/{target} Hz, Q {q}, gain {volume}", () =>
                    VerifyPipeline(rate, target, q, volume));
        }

        check("Parallel output filter requests retain independent state", () =>
            Parallel.For(0, 8, i => VerifyPipeline(22050, 48000, .577f + i * .1f, 1f)));
    }

    private static void VerifyEncoder(int rate, float q)
    {
        using var expectedStream = new MemoryStream();
        using var actualStream = new MemoryStream();
        using var expectedManager = new AudioStreamManager(AudioFormat.Pcm, rate, expectedStream);
        using var actualManager = new AudioStreamManager(AudioFormat.Pcm, rate, actualStream);
        var expectedFilter = CreateFilter(rate, q);
        var actualFilter = CreateFilter(rate, q);

        foreach (float[] signal in CreateBlocks(rate))
        {
            float[] expected = (float[])signal.Clone();
            float[] actual = (float[])signal.Clone();
            var expectedSamples = expected.AsSpan(1, expected.Length - 2);
            var actualSamples = actual.AsSpan(1, actual.Length - 2);
            ApplyScalar(expectedFilter, expectedSamples);
            expectedManager.WriteChunk(expectedSamples);
            actualManager.WriteChunk(actualSamples, actualFilter);
            RequireExact(expected, actual);
        }
        RequireOutput(expectedManager, actualManager, expectedStream, actualStream);
    }

    private static void VerifyPipeline(int rate, int target, float q, float volume)
    {
        using var expectedStream = new MemoryStream();
        using var actualStream = new MemoryStream();
        using var expectedManager = new AudioStreamManager(AudioFormat.Pcm, target, expectedStream);
        using var actualManager = new AudioStreamManager(AudioFormat.Pcm, target, actualStream);
        using var expectedResampler = rate == target ? null : new AudioOutputResampler(rate, target);
        using var actualResampler = rate == target ? null : new AudioOutputResampler(rate, target);
        var expectedVolume = new VolumeShifter(target, volume);
        var actualVolume = new VolumeShifter(target, volume);
        var expectedFilter = CreateFilter(rate, q);
        var actualFilter = CreateFilter(rate, q);

        foreach (float[] signal in CreateBlocks(rate))
        {
            float[] expected = (float[])signal.Clone();
            float[] actual = (float[])signal.Clone();
            var expectedSamples = expected.AsSpan(1, expected.Length - 2);
            var actualSamples = actual.AsSpan(1, actual.Length - 2);
            ApplyScalar(expectedFilter, expectedSamples);
            WriteOutput(expectedSamples, expectedManager, expectedResampler, null, expectedVolume);
            WriteOutput(actualSamples, actualManager, actualResampler, actualFilter, actualVolume);
            RequireExact(expected, actual);
        }

        expectedResampler?.Complete(expectedManager, expectedVolume);
        actualResampler?.Complete(actualManager, actualVolume);
        Flush(expectedVolume, expectedManager);
        Flush(actualVolume, actualManager);
        RequireOutput(expectedManager, actualManager, expectedStream, actualStream);
    }

    private static IEnumerable<float[]> CreateBlocks(int rate)
    {
        int index = 0;
        int[] lengths = [0, 1, 17, rate / 100, rate / 10 + 3, rate / 5, 1, 0, rate / 10 + 7];
        for (int block = 0; block < lengths.Length; block++)
        {
            int count = lengths[block];
            float[] samples = new float[count + 2];
            samples[0] = 123f;
            samples[^1] = -456f;
            // A silent interval must retain the prior filter history, not reset it.
            if (block != 5)
                for (int i = 0; i < count; i++, index++)
                    samples[i + 1] = .7f * MathF.Sin(index * .12f) + .21f * MathF.Cos(index * .51f);
            yield return samples;
        }
    }

    private static BiQuadFilter CreateFilter(int rate, float q) =>
        BiQuadFilter.LowPassFilter(rate, Math.Min(11000f, rate / 2f - 10f), q);

    private static void ApplyScalar(BiQuadFilter filter, Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i++) samples[i] = filter.Transform(samples[i]);
    }

    private static void Flush(VolumeShifter volume, AudioStreamManager manager)
    {
        Span<float> tail = stackalloc float[256];
        int count;
        while ((count = volume.Flush(tail)) != 0) manager.WriteChunk(tail[..count]);
    }

    private static void RequireExact(float[] expected, float[] actual)
    {
        if (!MemoryMarshal.AsBytes(expected.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(actual.AsSpan())))
            throw new InvalidOperationException("Output filter changed the PCM or wrote past the requested span.");
    }

    private static void RequireOutput(AudioStreamManager expected, AudioStreamManager actual,
        MemoryStream expectedStream, MemoryStream actualStream)
    {
        if (expected.SamplesWritten == 0 || actual.SamplesWritten != expected.SamplesWritten ||
            !expectedStream.ToArray().AsSpan().SequenceEqual(actualStream.ToArray()))
            throw new InvalidOperationException("The output PCM or sample count changed.");
    }
}
