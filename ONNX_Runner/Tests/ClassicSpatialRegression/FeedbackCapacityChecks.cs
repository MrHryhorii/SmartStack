using System.Reflection;
using System.Runtime.InteropServices;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Services.Audio.Spatial;

namespace ONNX_Runner.Tests;

internal static class FeedbackCapacityChecks
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(Action<string, bool> check)
    {
        var assembly = typeof(SpatialReverbKernel).Assembly;
        Type lineType = assembly.GetType("ONNX_Runner.Services.Audio.Spatial.SpatialFeedbackDelayLine4", true)!;
        Type frameType = assembly.GetType("ONNX_Runner.Services.Audio.Spatial.SpatialFrame4", true)!;
        var frameConstructor = frameType.GetConstructor([typeof(float), typeof(float), typeof(float), typeof(float)])!;
        var properties = new[] { "A", "B", "C", "D" }.Select(name => frameType.GetProperty(name)!).ToArray();
        var write = lineType.GetMethod("Write", Members)!;
        var read = lineType.GetMethod("ReadHistory", Members)!;
        var reset = lineType.GetMethod("Reset", Members)!;
        var storage = lineType.GetField("_samples", Members)!;
        uint[] pattern = [0, 0x80000000, 1, 0x80000001, 0x007fffff, 0x807fffff,
            0x00800000, 0x80800000, 0x3e800000, 0xbf000000, 0x3f000000, 0xbd800000];

        foreach (bool flush in new[] { false, true })
        foreach (int capacity in new[] { 5, 8, 9, 17, 127, 128, 129, 2329 })
        {
            object line = Activator.CreateInstance(lineType, Members, null, [capacity, flush], null)!;
            var samples = (float[])storage.GetValue(line)!;
            check($"Feedback stores four channels with three cubic guard frames/{capacity}/{flush}",
                samples.Length == 4 * (capacity + 3));
            bool exact = true;
            for (int n = 0; n < 2 * capacity + 17; n++)
            {
                foreach (int delay in new[] { 1, capacity / 2, capacity - 4 })
                for (int channel = 0; channel < 4; channel++)
                {
                    object frame = read.Invoke(line, [delay, channel])!;
                    for (int tap = 0; tap < 4; tap++)
                    {
                        int source = n - delay - tap;
                        uint expected = source < 0 ? 0 : SampleBits(source, channel, flush);
                        exact &= BitConverter.SingleToUInt32Bits((float)properties[tap].GetValue(frame)!) == expected;
                    }
                }
                object input = frameConstructor.Invoke(Enumerable.Range(0, 4)
                    .Select(channel => (object)BitConverter.UInt32BitsToSingle(SampleBits(n, channel, false))).ToArray());
                write.Invoke(line, [input]);
            }
            check($"Feedback taps retain independent channel bits through wrap/{capacity}/{flush}", exact);
            reset.Invoke(line, null);
            check($"Feedback reset clears storage and restarts write position/{capacity}/{flush}",
                samples.All(x => BitConverter.SingleToUInt32Bits(x) == 0)
                && (int)lineType.GetField("_position", Members)!.GetValue(line)! == 0);
        }

        var reverb = typeof(SpatialEffectsEngine).GetField("_profileReverb", Members)!;
        var feedback = typeof(SpatialReverbKernel).GetField("_lateFeedback", Members)!;
        var delays = typeof(SpatialReverbKernel).GetField("_lateDelays", Members)!;
        var depth = typeof(SpatialReverbKernel).GetField("_modulationDepth", Members)!;
        foreach (int rate in new[] { 8000, 22050, 48000, 192000 })
        foreach (SpatialEnvironment environment in Enum.GetValues<SpatialEnvironment>())
        {
            var engine = new SpatialEffectsEngine(rate, true);
            engine.ApplyEnvironment(Span<float>.Empty, environment, .5f);
            var kernel = reverb.GetValue(engine);
            if (kernel is null) continue;
            int capacity = ((int[])delays.GetValue(kernel)!).Max() + (int)MathF.Ceiling(2 * (float)depth.GetValue(kernel)!) + 5;
            check($"Feedback keeps full modulation and cubic history/{environment}/{rate}",
                ((float[])storage.GetValue(feedback.GetValue(kernel))!).Length == 4 * (capacity + 3));
        }

        var parameters = new SpatialReverbParameters(1, .85f, .3162f, .5929f, 1, 1.49f, .83f, 1,
            .5f, .3f, 1.25f, .1f, 4, 1, .9943f, 5000, 250, true);
        var position = typeof(SpatialReverbKernel).GetField("_position", Members)!;
        foreach (int rate in new[] { 8000, 22050, 48000, 192000 })
        foreach (bool flush in new[] { false, true })
        {
            var kernel = new SpatialReverbKernel(rate, parameters, flush);
            float[] input = new float[rate + 137], whole = new float[input.Length];
            for (int i = 0; i < rate / 3; i++) input[i] = (i % 71 - 35) * .001953125f;
            kernel.Process(input, whole);
            kernel.Reset();
            position.SetValue(kernel, int.MaxValue - 31);
            var split = (float[])input.Clone();
            for (int i = 0; i < split.Length; i += 127)
            {
                var part = split.AsSpan(i, Math.Min(127, split.Length - i));
                kernel.Process(part, part);
            }
            check($"Modulated feedback is partition and signed frame-wrap invariant/{rate}/{flush}",
                MemoryMarshal.AsBytes(whole.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(split.AsSpan())));
        }

        uint SampleBits(int frame, int channel, bool flush)
        {
            uint bits = pattern[(frame * 3 + channel * 5) % pattern.Length];
            return flush && float.IsSubnormal(BitConverter.UInt32BitsToSingle(bits)) ? bits & 0x80000000 : bits;
        }
    }
}
