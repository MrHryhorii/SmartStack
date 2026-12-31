using System.Runtime.InteropServices;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Services.Audio.Effects;

internal static class BoundedCrossfadeChecks
{
    private static readonly VoiceEffectType[] Effects =
    [
        VoiceEffectType.Telephone, VoiceEffectType.Overdrive, VoiceEffectType.G711MuLaw,
        VoiceEffectType.G711ALaw, VoiceEffectType.TacticalRadio
    ];

    internal static void Run(Action<string, Action> check)
    {
        foreach (int rate in new[] { 8000, 16000, 22050, 44100, 48000, 96000, 192000 })
        foreach (var effect in Effects)
        foreach (float amount in new[] { 0f, .02f, .5f, .9f, 1f })
            check($"Bounded crossfade preserves PCM across block boundaries: {effect}/{rate}/{amount}", () =>
            {
                float[] whole = Signal(rate, rate / 3 + 4099), split = (float[])whole.Clone();
                using var a = new AudioEffectsEngine(new(), rate);
                using var b = new AudioEffectsEngine(new(), rate);
                a.Reset(71239);
                b.Reset(71239);
                Require(a.ApplyEffect(whole, effect, amount) == whole.Length, "Whole processing lost PCM.");
                ProcessSplit(b, split, effect, amount);
                Require(Same(whole, split), "Block partition changed the signal.");
            });

        foreach (var effect in Effects)
        {
            check($"Bounded crossfade keeps reset and changing intensity exact: {effect}", () =>
            {
                const int rate = 22050;
                using var a = new AudioEffectsEngine(new(), rate);
                using var b = new AudioEffectsEngine(new(), rate);
                for (int pass = 0; pass < 2; pass++)
                {
                    a.Reset(9157);
                    b.Reset(9157);
                    foreach (float amount in new[] { .5f, .5f, 1f, .25f, 0f, .75f })
                    {
                        float[] whole = Signal(rate, 5137), split = (float[])whole.Clone();
                        a.ApplyEffect(Span<float>.Empty, effect, amount);
                        b.ApplyEffect(Span<float>.Empty, effect, amount);
                        Require(a.ApplyEffect(whole, effect, amount) == whole.Length, "Whole processing lost PCM.");
                        ProcessSplit(b, split, effect, amount);
                        Require(Same(whole, split), "Intensity or reset changed the signal.");
                    }
                }
            });
            check($"Bounded crossfade uses stack scratch for short blocks and a capped lease for long ones: {effect}", () =>
            {
                using var engine = new AudioEffectsEngine(new(), 48000);
                engine.Reset(71239);
                float[] samples = Signal(48000, 96017);
                using var events = new PoolEvents();
                events.Begin();
                try
                {
                    for (int offset = 0; offset < samples.Length; offset += 1024)
                    {
                        Span<float> block = samples.AsSpan(offset, Math.Min(samples.Length - offset, 1024));
                        Require(engine.ApplyEffect(block, effect, .5f) == block.Length, "Short processing lost PCM.");
                    }
                    Require(events.RentCount == 0, "Short processing rented dry scratch.");
                    Require(engine.ApplyEffect(samples, effect, .5f) == samples.Length, "Long processing lost PCM.");
                    Require(engine.ApplyEffect(samples, effect, 1f) == samples.Length, "Full wet lost PCM.");
                }
                finally { events.End(); }
                Require(events.RentCount == 1 && events.MaximumRentedLength <= 16384 && events.Outstanding == 0,
                    $"Expected one capped, returned lease; got {events.RentCount} / {events.MaximumRentedLength} / {events.Outstanding}.");
            });
        }
    }

    private static void ProcessSplit(AudioEffectsEngine engine, Span<float> signal, VoiceEffectType effect, float amount)
    {
        ReadOnlySpan<int> sizes = [1, 1023, 1024, 1025, 7, 4097, 31];
        int index = 0;
        while (!signal.IsEmpty)
        {
            int count = Math.Min(signal.Length, sizes[index++ % sizes.Length]);
            Require(engine.ApplyEffect(signal[..count], effect, amount) == count, "Split processing lost PCM.");
            signal = signal[count..];
        }
    }

    private static float[] Signal(int rate, int length)
    {
        float[] signal = new float[length];
        for (int i = 0; i < length; i++)
        {
            if (i % (rate / 10) < rate / 100) continue;
            double t = i / (double)rate;
            signal[i] = .17f * (float)Math.Sin(2 * Math.PI * (137 * t + 80 * t * t))
                + .04f * (float)Math.Sin(2 * Math.PI * 741 * t);
        }
        signal[0] = -0f;
        signal[1] = float.Epsilon;
        signal[1023] = 1.25f;
        signal[1024] = -1.25f;
        return signal;
    }

    private static bool Same(ReadOnlySpan<float> a, ReadOnlySpan<float> b) =>
        MemoryMarshal.AsBytes(a).SequenceEqual(MemoryMarshal.AsBytes(b));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
