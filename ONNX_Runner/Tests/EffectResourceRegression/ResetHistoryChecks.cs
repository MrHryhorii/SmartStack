using System.Reflection;
using System.Runtime.InteropServices;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Services.Audio.Effects;

internal static class ResetHistoryChecks
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    internal static void Run(Action<string, Action> check)
    {
        foreach (int rate in new[] { 8000, 22050, 48000, 192000 })
        {
            check($"Cassette reset clears and releases dormant reference history: {rate}", () =>
            {
                using var engine = new AudioEffectsEngine(new(), rate);
                engine.Reset(123456);
                engine.ApplyEffect(Signal(rate, false), VoiceEffectType.LoFiTape, .5f);
                object tape = Field(engine, "_tape")!;
                object delay = Field(tape, "ReferenceDelay")!;
                float[] samples = (float[])Field(delay, "_buf")!;
                Require(samples.Any(x => x != 0), "The reference delay did not contain audio.");

                // The tape can be inactive when the request is reset.
                engine.ApplyEffect(Signal(rate, true), VoiceEffectType.Telephone, 1);
                engine.Reset(9157);
                Require(samples.All(x => x == 0), "Reset retained cassette PCM.");
                Require((int)Field(delay, "_writePos")! == 0, "Reset retained the delay position.");
                tape = Field(engine, "_tape")!;
                Require(Field(tape, "ReferenceDelay") is null && Field(tape, "PreHp") is null &&
                    Field(tape, "HissColor") is null, "Reset retained the previous cassette state.");

                CheckNext(engine, rate, VoiceEffectType.LoFiTape);
            });

            check($"Ring reset clears dormant power history without replacing it: {rate}", () =>
            {
                using var engine = new AudioEffectsEngine(new(), rate);
                engine.Reset(123456);
                engine.ApplyEffect(Signal(rate, false), VoiceEffectType.RingModulator, .5f);
                object level = Field(Field(engine, "_ring")!, "Level")!;
                Array frames = (Array)Field(level, "_frames")!;
                object zero = Activator.CreateInstance(frames.GetType().GetElementType()!)!;
                Require(frames.Cast<object>().Any(x => !x.Equals(zero)), "The power window was not populated.");

                engine.ApplyEffect(Signal(rate, true), VoiceEffectType.Telephone, 1);
                engine.Reset(9157);
                Require(ReferenceEquals(level, Field(Field(engine, "_ring")!, "Level")),
                    "Reset replaced the reusable level matcher.");
                Require(frames.Cast<object>().All(x => x.Equals(zero)), "Reset retained the power window.");
                Require((int)Field(level, "_pendingSamples")! == 0, "Reset retained pending power samples.");

                CheckNext(engine, rate, VoiceEffectType.RingModulator);
            });
        }
    }

    private static void CheckNext(AudioEffectsEngine reused, int rate, VoiceEffectType effect)
    {
        using var fresh = new AudioEffectsEngine(new(), rate);
        fresh.Reset(9157);
        float[] second = Signal(rate, true);
        float[] expected = (float[])second.Clone();
        reused.ApplyEffect(second, effect, .5f);
        fresh.ApplyEffect(expected, effect, .5f);
        Require(MemoryMarshal.AsBytes(second.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(expected.AsSpan())),
            "Reset changed the next request's samples.");
        reused.Reset(9157);
        long before = GC.GetAllocatedBytesForCurrentThread();
        reused.Reset(9157);
        Require(GC.GetAllocatedBytesForCurrentThread() == before, "Reset allocated managed memory.");
    }

    private static float[] Signal(int rate, bool second)
    {
        float[] samples = new float[rate / 2 + 17];
        for (int i = second ? rate / 30 : 0; i < samples.Length; i++)
            samples[i] = .2f * MathF.Sin((second ? 327f : 193f) * 2 * MathF.PI * i / rate)
                + .08f * MathF.Cos(.117f * i);
        return samples;
    }

    private static object? Field(object value, string name) => value.GetType().GetField(name, Fields)!.GetValue(value);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
