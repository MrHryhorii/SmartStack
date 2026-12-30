using System.Reflection;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Services.Audio.Spatial;

namespace ONNX_Runner.Tests;

internal static class EarlyInputChecks
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(Action<string, bool> check)
    {
        Type lineType = typeof(SpatialReverbKernel).Assembly.GetType(
            "ONNX_Runner.Services.Audio.Spatial.SpatialMonoDelayLine", throwOnError: true)!;
        uint[] pattern = [0, 0x80000000, 1, 0x80000001, 0x007fffff, 0x807fffff,
            0x00800000, 0x80800000, 0x3e800000, 0xbf000000];

        foreach (bool flush in new[] { false, true })
        {
            object line = Activator.CreateInstance(lineType, Members, null, [6, flush], null)!;
            var read = lineType.GetMethod("Read", Members)!.CreateDelegate<Func<int, float>>(line);
            var write = lineType.GetMethod("Write", Members)!.CreateDelegate<Action<int, float>>(line);
            var reset = lineType.GetMethod("Reset", Members)!.CreateDelegate<Action>(line);
            var samples = (float[])lineType.GetField("_samples", Members)!.GetValue(line)!;
            check($"Mono history rounds capacity without duplicating channels/{flush}", samples.Length == 8);

            uint[] expected = new uint[8];
            const int start = int.MaxValue - 5;
            bool matches = true;
            // Writes cross both ring wraparound and the signed frame-index boundary.
            for (int i = 0; i < 41; i++)
            {
                int frame = unchecked(start + i);
                uint value = pattern[i % pattern.Length];
                float sample = BitConverter.UInt32BitsToSingle(value);
                expected[(uint)frame % 8] = flush && float.IsSubnormal(sample) ? value & 0x80000000 : value;
                write(frame, sample);
                for (int tap = 0; tap < expected.Length; tap++)
                {
                    int index = unchecked(frame - tap);
                    matches &= BitConverter.SingleToUInt32Bits(read(index)) == expected[(uint)index % 8];
                }
            }
            check($"Independent mono taps retain bit patterns across wraparound/{flush}", matches);
            reset();
            check($"Mono history clears every retained sample/{flush}",
                samples.All(x => BitConverter.SingleToUInt32Bits(x) == 0));
        }

        var reverbField = typeof(SpatialEffectsEngine).GetField("_profileReverb", Members)!;
        var earlyField = typeof(SpatialReverbKernel).GetField("_earlyInput", Members)!;
        var tapsField = typeof(SpatialReverbKernel).GetField("_earlyTaps", Members)!;
        foreach (int rate in new[] { 8000, 22050, 48000, 192000 })
        foreach (SpatialEnvironment environment in Enum.GetValues<SpatialEnvironment>())
        {
            var engine = new SpatialEffectsEngine(rate, true);
            engine.ApplyEnvironment(Span<float>.Empty, environment, .5f);
            var kernel = reverbField.GetValue(engine);
            if (kernel is null) continue;

            object early = earlyField.GetValue(kernel)!;
            int[] taps = (int[])tapsField.GetValue(kernel)!;
            int capacity = 1;
            while (capacity <= taps.Max()) capacity <<= 1;
            int stored = ((float[])lineType.GetField("_samples", Members)!.GetValue(early)!).Length;
            check($"Profile early history stores one sample per frame/{environment}/{rate}",
                stored == capacity);
        }
    }
}
