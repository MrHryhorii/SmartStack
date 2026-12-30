using System.Runtime.InteropServices;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Services.Audio.Spatial;

namespace ONNX_Runner.Tests;

internal static class EnvironmentSwitchChecks
{
    internal static void Run(Action<string, bool> check)
    {
        const SpatialEnvironment inner = SpatialEnvironment.InnerVoice;
        foreach (int rate in new[] { 8000, 22050, 48000 })
        foreach (bool flush in new[] { false, true })
        {
            var signal = new float[rate / 8];
            ClassicSpatialTestData.Signal(rate, signal.Length).CopyTo(signal, 0);
            foreach (SpatialEnvironment env in Enum.GetValues<SpatialEnvironment>())
            {
                if (env is SpatialEnvironment.None or inner) continue;
                string name = $"{env}/{rate}/{flush}";
                var engine = new SpatialEffectsEngine(rate, flush);
                engine.ApplyEnvironment((float[])signal.Clone(), inner, 1f);

                // A newly selected profile starts with fresh state.
                float[] switched = (float[])signal.Clone(), fresh = (float[])signal.Clone();
                engine.ApplyEnvironment(switched, env, .5f);
                new SpatialEffectsEngine(rate, flush).ApplyEnvironment(fresh, env, .5f);
                check($"Fresh profile after InnerVoice/{name}", Bits(switched, fresh));

                // Returning to the retained InnerVoice bank must not resume old reflections.
                float[] returned = new float[rate / 4], silent = new float[rate / 4];
                var reference = new SpatialEffectsEngine(rate, flush);
                engine.ApplyEnvironment(returned, inner, .5f);
                reference.ApplyEnvironment(silent, inner, .5f);
                check($"Re-entered InnerVoice drains no old audio/{name}", Bits(returned, silent));
                returned = (float[])signal.Clone();
                fresh = (float[])signal.Clone();
                engine.ApplyEnvironment(returned, inner, .5f);
                reference.ApplyEnvironment(fresh, inner, .5f);
                check($"Re-entered InnerVoice matches fresh processor/{name}", Bits(returned, fresh));

                // Explicit Reset still clears the active cached bank and its filters.
                engine.Reset();
                returned = (float[])signal.Clone();
                fresh = (float[])signal.Clone();
                engine.ApplyEnvironment(returned, inner, 1f);
                new SpatialEffectsEngine(rate, flush).ApplyEnvironment(fresh, inner, 1f);
                check($"Explicit reset after switching/{name}", Bits(returned, fresh));
            }

            // None and zero intensity are bypass operations, not profile changes.
            var continuous = new SpatialEffectsEngine(rate, flush);
            var bypassed = new SpatialEffectsEngine(rate, flush);
            continuous.ApplyEnvironment((float[])signal.Clone(), inner, .5f);
            bypassed.ApplyEnvironment((float[])signal.Clone(), inner, .5f);
            float[] gap = (float[])signal.Clone();
            bypassed.ApplyEnvironment(gap, SpatialEnvironment.None, 1f);
            bypassed.ApplyEnvironment(gap, SpatialEnvironment.Room, 0f);
            check($"Bypassed block remains untouched/{rate}/{flush}", Bits(gap, signal));
            float[] tailA = new float[rate / 4], tailB = new float[rate / 4];
            continuous.ApplyEnvironment(tailA, inner, .5f);
            bypassed.ApplyEnvironment(tailB, inner, .5f);
            check($"Bypass retains active InnerVoice history/{rate}/{flush}", Bits(tailA, tailB));
        }
    }

    private static bool Bits(float[] a, float[] b) =>
        MemoryMarshal.AsBytes(a.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(b.AsSpan()));
}
