using System.Reflection;
using System.Runtime.InteropServices;
using ONNX_Runner.Services.Audio.Spatial;

namespace ONNX_Runner.Tests;

internal static class EchoCapacityChecks
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(Action<string, bool> check)
    {
        uint[] bits = [0, 0x80000000, 1, 0x80000001, 0x007fffff, 0x807fffff,
            0x3e800000, 0xbf000000, 0x00800000, 0x80800000];
        foreach (int delay in new[] { 0, 1, 2, 3, 7, 8, 9, 127, 128, 129, 6615, 14400, 768000 })
        {
            var line = new SpatialTapDelay(delay);
            check($"Single delay stores exactly its delay length/{delay}", Capacity(line) == delay);
            int count = checked(2 * delay + 17);
            bool exact = true;
            for (int i = 0; i < count; i++)
            {
                float input = BitConverter.UInt32BitsToSingle(bits[i % bits.Length]);
                uint expected = i >= delay ? bits[(i - delay) % bits.Length] : 0;
                if (delay == 0 || i % 2 == 0)
                {
                    exact &= BitConverter.SingleToUInt32Bits(line.Process(input)) == expected;
                    continue;
                }
                // Read is non-advancing and sees the sample overwritten by Write.
                exact &= BitConverter.SingleToUInt32Bits(line.Read()) == expected;
                exact &= BitConverter.SingleToUInt32Bits(line.Read()) == expected;
                line.Write(input);
            }
            check($"Single delay bitwise history through repeated wrap/{delay}", exact);
            line.Reset();
            check($"Single delay reset restores its initial return/{delay}",
                BitConverter.SingleToUInt32Bits(line.Process(.25f)) == (delay == 0 ? 0x3e800000u : 0u));

            if (delay != 0) continue;
            check("Zero delay Read remains invalid", Throws(() => line.Read()));
            check("Zero delay Write remains invalid", Throws(() => line.Write(1)));
        }

        foreach (int rate in new[] { 8000, 22050, 48000, 96000, 192000 })
        {
            SpatialEchoParameters[] parameters =
            [
                new(0, 0, .5f, 0),
                new(1f / rate, 0, .5f, .4f),
                new(3f / rate, 7f / rate, .5f, .7f),
                new(.18f, .25f, .5f, .4f),
                new(.25f, 0, 0, 1),
                new(2, 2, .99f, 0)
            ];
            foreach (var p in parameters)
            {
                var echo = new SpatialEchoKernel(rate, p);
                int first = Math.Max((int)(p.DelaySeconds * rate + .5f), 1);
                int second = first + (int)(p.AdditionalDelaySeconds * rate + .5f);
                string name = $"{rate}/{first}/{second}/{p.Feedback}";
                check($"Dual echo stores exactly its longest delay/{name}",
                    Capacity(echo) == second && echo.FirstTapDelaySamples == first && echo.SecondTapDelaySamples == second);
                int count = Math.Max(97, (p.DelaySeconds == 2 ? second : 3 * second) + 17);
                float[] input = new float[count], whole = new float[count];
                for (int i = 0; i < count; i++) input[i] = (i % 17 - 8) * .015625f + .0009765625f;
                echo.Process(input, whole);
                if (p.Feedback == 0)
                {
                    bool exact = true;
                    for (int i = 0; i < count; i++)
                    {
                        float a = i >= first ? input[i - first] : 0;
                        float b = i >= second ? input[i - second] : 0;
                        exact &= BitConverter.SingleToUInt32Bits(whole[i]) == BitConverter.SingleToUInt32Bits(a + b);
                    }
                    check($"Dual echo independent no-feedback tap reference/{name}", exact);
                }
                else
                {
                    check($"Dual echo remains finite with feedback/{name}", whole.All(float.IsFinite));
                }
                echo.Reset();
                var partitioned = (float[])input.Clone();
                for (int i = 0; i < count; i += 127)
                {
                    var part = partitioned.AsSpan(i, Math.Min(127, count - i));
                    echo.Process(part, part);
                }
                check($"Dual echo reset and in-place partition invariance/{name}",
                    MemoryMarshal.AsBytes(whole.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(partitioned.AsSpan())));
            }
        }
    }

    private static int Capacity(object delay) =>
        ((float[])delay.GetType().GetField("_samples", Members)!.GetValue(delay)!).Length;

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (InvalidOperationException) { return true; }
    }
}
