using System.Reflection;
using System.Runtime.InteropServices;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Services.Audio.Effects;

internal static class TapeCalibrationChecks
{
    private const BindingFlags StaticHidden = BindingFlags.Static | BindingFlags.NonPublic;
    private static readonly Type Engine = typeof(AudioEffectsEngine);
    private static readonly Type Cache = Engine.GetNestedType("TapeCalibration", BindingFlags.NonPublic)!;
    private static readonly MethodInfo Get = Cache.GetMethod("Get", StaticHidden)!;
    private static readonly MethodInfo Calculate = Engine.GetMethod("TapeNoiseEnergy", StaticHidden)!;
    private static readonly FieldInfo Entries = Cache.GetField("Entries", StaticHidden)!;

    internal static void Run(Action<string, Action> check)
    {
        foreach (int rate in new[] { 8000, 11025, 12345, 16000, 22050, 24000, 37891, 44100, 48000, 96000, 123456, 192000 })
            check($"Cassette calibration is exact and reused: {rate}", () =>
            {
                Verify(rate);
                object entry = FindEntry(rate);
                for (int i = 0; i < 4; i++) Verify(rate);
                Require(ReferenceEquals(entry, FindEntry(rate)), "A cache hit replaced its calibration.");
            });

        check("Cassette calibration remains bounded and exact after eviction", () =>
        {
            const int count = 16;
            int[] rates = Enumerable.Range(0, count + 8).Select(i => 12000 + i * 1234).ToArray();
            foreach (int rate in rates) Verify(rate);
            Array entries = GetEntries();
            Require(entries.Length == count, "Calibration cache is not bounded.");
            Require(entries.Cast<object?>().Count(e => e != null) == count, "Unexpected cache occupancy.");
            foreach (int rate in rates) Verify(rate);
            VerifyUniqueEntries();
        });

        check("Cassette calibration is race-safe at common and arbitrary rates", () =>
        {
            Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
            {
                int rate = i % 2 == 0 ? 22050 : 12000 + i * 1234;
                Verify(rate);
            });
            VerifyUniqueEntries();
        });

        foreach (int rate in new[] { 22050, 48000, 192000 })
            check($"Cassette calibration does not share playback histories: {rate}", () =>
            {
                using var a = new AudioEffectsEngine(new(), rate);
                using var b = new AudioEffectsEngine(new(), rate);
                a.Reset(71239);
                b.Reset(71239);
                for (int block = 0; block < 5; block++)
                {
                    float[] x = new float[rate / 10 + 17];
                    for (int i = 0; i < x.Length; i++)
                        x[i] = block == 2 ? 0f : .2f * MathF.Sin(2f * MathF.PI * 237f * i / rate);
                    float[] y = (float[])x.Clone();
                    float amount = block % 2 == 0 ? .5f : 1f;
                    a.ApplyEffect(x, VoiceEffectType.LoFiTape, amount);
                    b.ApplyEffect(y, VoiceEffectType.LoFiTape, amount);
                    Require(MemoryMarshal.AsBytes(x.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(y.AsSpan())),
                        "Independent engines did not keep identical isolated playback histories.");
                }
            });
    }

    private static void Verify(int rate)
    {
        object values = Get.Invoke(null, [rate])!;
        object hiss = values.GetType().GetField("Item1")!.GetValue(values)!;
        object grain = values.GetType().GetField("Item2")!.GetValue(values)!;
        object expectedHiss = Calculate.Invoke(null, [rate, true, true])!;
        object expectedGrain = Calculate.Invoke(null, [rate, false, false])!;
        Require(SameEnergy(hiss, expectedHiss) && SameEnergy(grain, expectedGrain),
            $"Cached noise energy differs from direct calibration at {rate} Hz.");
    }

    private static bool SameEnergy(object a, object b)
    {
        foreach (string name in new[] { "Dry", "Cross", "Wet" })
        {
            PropertyInfo property = a.GetType().GetProperty(name)!;
            if (BitConverter.DoubleToInt64Bits((double)property.GetValue(a)!) !=
                BitConverter.DoubleToInt64Bits((double)property.GetValue(b)!)) return false;
        }
        return true;
    }

    private static Array GetEntries() => (Array)Entries.GetValue(null)!;
    private static int Rate(object entry) => (int)entry.GetType().GetProperty("SampleRate")!.GetValue(entry)!;
    private static object FindEntry(int rate) => GetEntries().Cast<object?>().First(e => e != null && Rate(e) == rate)!;

    private static void VerifyUniqueEntries()
    {
        int[] rates = GetEntries().Cast<object?>().Where(e => e != null).Select(e => Rate(e!)).ToArray();
        Require(rates.Length <= 16 && rates.Distinct().Count() == rates.Length, "Cache retained duplicate rates or exceeded its bound.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
