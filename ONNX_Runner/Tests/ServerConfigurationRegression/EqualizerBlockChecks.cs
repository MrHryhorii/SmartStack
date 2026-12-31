using NAudio.Dsp;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Services.Audio;

internal static class EqualizerBlockChecks
{
    internal static void Run(Action<string, Action> check)
    {
        string?[][] profiles = AudioEqualizerProfiles.Ids.Select(id => new string?[] { id })
            .Append(AudioEqualizerProfiles.Ids.Cast<string?>().ToArray())
            .Append(Enumerable.Repeat<string?>(AudioEqualizerProfiles.Ids[7], 16).ToArray())
            .Append([null, "unknown", "  HANDSET-CLASS-DEVICE ", AudioEqualizerProfiles.Ids[0],
                AudioEqualizerProfiles.Ids[7], AudioEqualizerProfiles.Ids[7]])
            .ToArray();

        foreach (int rate in new[] { 8000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 96000, 192000 })
            check($"Equalizer block processing preserves the scalar cascade exactly at {rate} Hz", () =>
            {
                float[] source = new float[8193];
                var random = new Random(781 + rate);
                for (int i = 0; i < 2049; i++)
                    source[i] = (float)(random.NextDouble() * 2 - 1);
                source[0] = -0f;
                source[1] = float.Epsilon;
                source[2] = -float.Epsilon;
                source[3] = 2f;
                source[4] = -2f;
                source[4097] = .000001f;
                source[4098] = -.000001f;

                foreach (string?[] ids in profiles)
                {
                    float[] expected = (float[])source.Clone();
                    ApplyScalar(expected, ids, rate);
                    foreach (int block in new[] { source.Length, 1, 17, Math.Max(1, rate / 100) })
                    {
                        var equalizer = AudioEqualizer.Create(ids, rate)!;
                        float[] guarded = new float[source.Length + 2];
                        guarded[0] = 123f;
                        guarded[^1] = -456f;
                        source.CopyTo(guarded, 1);
                        equalizer.Apply(Span<float>.Empty);
                        for (int offset = 0; offset < source.Length; offset += block)
                            equalizer.Apply(guarded.AsSpan(offset + 1, Math.Min(block, source.Length - offset)));
                        equalizer.Apply(Span<float>.Empty);
                        if (guarded[0] != 123f || guarded[^1] != -456f)
                            throw new InvalidOperationException("Equalizer wrote outside the requested PCM range.");
                        for (int i = 0; i < expected.Length; i++)
                            if (BitConverter.SingleToInt32Bits(guarded[i + 1]) != BitConverter.SingleToInt32Bits(expected[i]))
                                throw new InvalidOperationException($"Scalar cascade differs at {rate} Hz, block {block}, sample {i}.");
                    }
                }
            });
    }

    private static void ApplyScalar(Span<float> samples, IReadOnlyList<string?> ids, int rate)
    {
        float nyquist = rate * .5f;
        foreach (string? id in ids.Take(AudioEqualizerProfiles.MaxProfilesPerRequest))
        {
            var profile = AudioEqualizerProfiles.Find(id);
            if (profile == null) continue;
            ApplySection(samples, BiQuadFilter.HighPassFilter(rate,
                Math.Min(profile.HighPassHz, nyquist * .95f), profile.QFactor));
            if (profile.LowPassHz < nyquist)
                ApplySection(samples, BiQuadFilter.LowPassFilter(rate, profile.LowPassHz, profile.QFactor));
            foreach (var band in profile.Bands)
                if (band.FrequencyHz < nyquist * .95f)
                    ApplySection(samples, BiQuadFilter.PeakingEQ(rate, band.FrequencyHz, band.QFactor, band.GainDb));
        }
    }

    private static void ApplySection(Span<float> samples, BiQuadFilter filter)
    {
        for (int i = 0; i < samples.Length; i++)
            samples[i] = filter.Transform(samples[i]);
    }
}
