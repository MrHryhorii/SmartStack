using System.Runtime.InteropServices;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Services.Audio;
using ONNX_Runner.Services.Audio.Spatial;

namespace ONNX_Runner.Tests;

internal static class SubnormalChecks
{
    internal static void Run(Action<string, bool> check)
    {
        uint[] bits = [0, 0x80000000, 1, 0x80000001, 0x007fffff, 0x807fffff,
            0x00800000, 0x80800000, 0x3f800000, 0xbf800000, 0x7f7fffff, 0xff7fffff,
            0x7f800000, 0xff800000, 0x7fc12345, 0xffc12345];
        foreach (uint value in bits)
        {
            float input = BitConverter.UInt32BitsToSingle(value);
            uint expected = float.IsSubnormal(input) ? value & 0x80000000 : value;
            check($"Subnormal-only signed flush/{value:X8}",
                BitConverter.SingleToUInt32Bits(Dsp.FlushSubnormal(input)) == expected);
        }

        foreach (int rate in new[] { 8000, 22050, 48000 })
        foreach (SpatialEnvironment environment in Enum.GetValues<SpatialEnvironment>())
        {
            float[] signal = new float[rate];
            ClassicSpatialTestData.Signal(rate, rate / 10).CopyTo(signal, 0);
            signal[rate / 2] = .05f;
            foreach (float amount in new[] { .5f, 1f })
            {
                string name = $"{environment}/{rate}/{amount}";
                float[] exact = (float[])signal.Clone(), explicitExact = (float[])signal.Clone();
                float[] realtime = (float[])signal.Clone(), split = (float[])signal.Clone();
                new SpatialEffectsEngine(rate).ApplyEnvironment(exact, environment, amount);
                new SpatialEffectsEngine(rate, false).ApplyEnvironment(explicitExact, environment, amount);
                var engine = new SpatialEffectsEngine(rate, true);
                engine.ApplyEnvironment(realtime, environment, amount);
                var streaming = new SpatialEffectsEngine(rate, true);
                for (int offset = 0; offset < split.Length; offset += 127)
                    streaming.ApplyEnvironment(split.AsSpan(offset, Math.Min(127, split.Length - offset)), environment, amount);
                check($"Default preserves exact mode/{name}", Bits(exact, explicitExact));
                check($"Realtime preserves signal and acoustic decay/{name}",
                    realtime.All(float.IsFinite) && Within(exact, realtime));
                check($"Realtime block invariance/{name}", Bits(realtime, split));
                engine.Reset();
                float[] reset = (float[])signal.Clone();
                engine.ApplyEnvironment(reset, environment, amount);
                check($"Realtime reset/{name}", Bits(realtime, reset));
            }
        }

        // The public kernel retains gradual underflow by default, even for non-audio-sized input.
        const int sampleRate = 22050;
        var parameters = new SpatialReverbParameters(1, 1, .32f, .89f, 1, 1.49f, .83f, 1,
            .05f, .007f, 1.26f, .011f, .25f, 0, .994f, 5000, 250, true);
        var precise = new SpatialReverbKernel(sampleRate, parameters);
        var explicitPrecise = new SpatialReverbKernel(sampleRate, parameters, false);
        var fast = new SpatialReverbKernel(sampleRate, parameters, true);
        float[] tiny = new float[sampleRate / 2], a = new float[tiny.Length], b = new float[tiny.Length], c = new float[tiny.Length];
        tiny[0] = BitConverter.UInt32BitsToSingle(0x007fffff);
        precise.Process(tiny, a);
        explicitPrecise.Process(tiny, b);
        fast.Process(tiny, c);
        check("Exact kernel retains subnormal reflections", a.Any(float.IsSubnormal));
        check("Exact kernel default and explicit mode match", Bits(a, b));
        check("Realtime kernel suppresses tiny reflections", c.All(x => x == 0));
    }

    private static bool Bits(float[] a, float[] b) =>
        MemoryMarshal.AsBytes(a.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(b.AsSpan()));

    private static bool Within(float[] a, float[] b)
    {
        for (int i = 0; i < a.Length; i++)
            if (Math.Abs((double)a[i] - b[i]) > 1e-30) return false;
        return true;
    }
}
