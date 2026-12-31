using System.Reflection;
using System.Runtime.InteropServices;
using ONNX_Runner.Services.Audio.Effects;
using ONNX_Runner.Services.Audio.Levels;

internal static class RobotBlendChecks
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private delegate void MixBlock(ReadOnlySpan<float> dry, Span<float> wet);

    internal static void Run(Action<string, Action> check, Func<float[], int, float, int, int, float[]> render)
    {
        foreach (int rate in new[] { 8000, 16000, 22050, 24000, 44100, 48000, 96000, 192000 })
            check($"Robot intensity tracks the endpoint-power curve at {rate} Hz", () =>
            {
                const float amplitude = .16f;
                var signal = Syllables(rate, amplitude, .2);
                float[] dry = signal.Samples, wet = render(dry, rate, 1, 257, 17);
                var previous = new List<double>();
                var current = new List<double>();
                for (int step = 1; step < 10; step++)
                {
                    float amount = step / 10f;
                    float[] actual = render(dry, rate, amount, 257, 17);
                    float[] legacy = (float[])wet.Clone();
                    new StreamingPowerMatchedMixer(rate).Mix(dry, legacy, amount);
                    for (int word = 2; word < 5; word++)
                    {
                        int start = signal.Lead + word * signal.Stride;
                        int end = start + signal.Length;
                        int edge = rate / 50;
                        foreach ((int from, int to) in new[] { (start, start + edge), (end - edge, end), (start, end) })
                        {
                            double target = (1 - (double)amount) * Power(dry, from, to) + amount * Power(wet, from, to);
                            previous.Add(Math.Abs(Db(Power(legacy, from, to), target)));
                            current.Add(Math.Abs(Db(Power(actual, from, to), target)));
                        }
                    }
                }
                Require(Median(current) < Median(previous), "Partial Robot did not move closer to the endpoint-power curve.");
            });

        check("Robot half-intensity recovers final voiced samples without removing spectral phase", () =>
        {
            const int rate = 24000;
            var signal = Syllables(rate, .16f, .2);
            float[] dry = signal.Samples, wet = render(dry, rate, 1, 257, 17);
            float[] actual = render(dry, rate, .5f, 31, 7);
            float[] legacy = (float[])wet.Clone();
            new StreamingPowerMatchedMixer(rate).Mix(dry, legacy, .5f);
            var correctedErrors = new List<double>();
            var legacyErrors = new List<double>();
            for (int word = 2; word < 5; word++)
            {
                int end = signal.Lead + word * signal.Stride + signal.Length;
                int start = end - rate / 50;
                double target = .5 * (Power(dry, start, end) + Power(wet, start, end));
                correctedErrors.Add(Math.Abs(Db(Power(actual, start, end), target)));
                legacyErrors.Add(Math.Abs(Db(Power(legacy, start, end), target)));
            }
            Require(Median(legacyErrors) > 7, "The cancellation regression signal changed.");
            Require(Median(correctedErrors) < 3, "The final voiced samples still suffer from the old cancellation dip.");
        });

        foreach (int rate in new[] { 22050, 48000, 192000 })
            check($"Robot partial blend remains stable after silence at {rate} Hz", () =>
            {
                var signal = Syllables(rate, .004f, .9);
                float[] audio = render(signal.Samples, rate, .5f, rate / 100, 17);
                double last = -1;
                for (int word = 2; word < 5; word++)
                {
                    int start = signal.Lead + word * signal.Stride;
                    double power = Power(audio, start, start + rate / 50);
                    if (last > 0) Require(Math.Abs(Db(power, last)) < 1, "Identical voiced onsets changed after a pause.");
                    last = power;
                }
            });

        check("Robot blend moves monotonically between steady endpoint powers", () =>
        {
            const int rate = 22050;
            float[] dry = Enumerable.Range(0, rate).Select(i => .12f * MathF.Sin(2 * MathF.PI * 191 * i / rate)).ToArray();
            foreach (float scale in new[] { .4f, 2.5f })
            {
                float[] wet = dry.Select(x => scale * x).ToArray();
                double dryPower = Power(dry, rate / 2, rate), wetPower = Power(wet, rate / 2, rate);
                double previous = dryPower;
                for (int step = 0; step <= 10; step++)
                {
                    float amount = step / 10f;
                    var (prepare, mix) = CreateMixer(rate);
                    prepare(amount);
                    float[] output = (float[])wet.Clone();
                    mix(dry, output);
                    double actual = Power(output, rate / 2, rate);
                    double target = (1 - (double)amount) * dryPower + amount * wetPower;
                    Require(Math.Abs(Db(actual, target)) < .1, "Steady power did not follow the intensity.");
                    Require(scale < 1 ? actual <= previous + 1e-12 : actual >= previous - 1e-12,
                        "The intensity curve reversed its direction.");
                    previous = actual;
                }
            }
        });

        check("Robot mix preserves endpoints, silence, DC and bounded cancellation", () =>
        {
            const int rate = 22050;
            float[] dry = Enumerable.Range(0, rate).Select(i => .2f * MathF.Sin(2 * MathF.PI * 173 * i / rate)).ToArray();
            float[] wet = dry.Select(x => -.8f * x).ToArray();
            var (prepare, mix) = CreateMixer(rate);
            foreach (float position in new[] { 0f, 1f })
            {
                float[] output = (float[])wet.Clone();
                prepare(position);
                mix(dry, output);
                Require(Same(output, position == 0 ? dry : wet), "An endpoint changed.");
            }
            prepare(.5f);
            float[] mixed = (float[])wet.Clone();
            mix(dry, mixed);
            for (int i = 0; i < mixed.Length; i++)
            {
                float linear = (float)(.5 * dry[i] + .5 * wet[i]);
                Require(float.IsFinite(mixed[i]) && Math.Abs(mixed[i]) <= Math.Abs(linear) * 6 + 1e-8,
                    "Cancellation correction exceeded its gain bound.");
            }
            prepare(1); prepare(.5f);
            float[] silence = new float[rate], tail = (float[])dry.Clone();
            mix(silence, tail);
            for (int i = 0; i < tail.Length; i++)
                Require(tail[i] == dry[i] * .5f, "Silence amplified a residual wet voice.");

            prepare(1); prepare(.5f);
            Array.Fill(dry, .02f); Array.Fill(wet, -.015f);
            float expected = (float)(.5 * dry[0] + .5 * wet[0]);
            mix(dry, wet);
            Require(wet.All(x => Math.Abs(x - expected) < 1e-7f), "Constant reference offset established makeup gain.");

            prepare(1); prepare(.5f);
            for (int i = 0; i < dry.Length; i++) { dry[i] = (i & 1) == 0 ? 1e-8f : -1e-8f; wet[i] = -.8f * dry[i]; }
            float[] quiet = wet.Select((x, i) => (float)(.5 * dry[i] + .5 * x)).ToArray();
            mix(dry, wet);
            Require(Same(wet, quiet), "Inaudible rumble established makeup gain.");
        });

        check("Robot partial blend uses no managed allocations after preparation", () =>
        {
            var (prepare, mix) = CreateMixer(48000);
            var input = Syllables(48000, .16f, .2).Samples[..4096];
            float[] wet = (float[])input.Clone();
            prepare(.5f);
            for (int i = 0; i < 32; i++) { input.CopyTo(wet, 0); mix(input, wet); }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 128; i++) { input.CopyTo(wet, 0); mix(input, wet); }
            Require(GC.GetAllocatedBytesForCurrentThread() == before, "Mixing allocated managed memory.");
        });
    }

    private static (Action<float> Prepare, MixBlock Mix) CreateMixer(int rate)
    {
        Type type = typeof(AudioEffectsEngine).Assembly.GetType("ONNX_Runner.Services.Audio.Levels.RobotBlendLevelMatcher")!;
        object mixer = Activator.CreateInstance(type, Hidden, null, [rate], null)!;
        var mixSample = type.GetMethod("MixPreparedSample", Hidden)!.CreateDelegate<Func<float, float, float>>(mixer);
        return (type.GetMethod("Prepare", Hidden)!.CreateDelegate<Action<float>>(mixer), Mix);

        void Mix(ReadOnlySpan<float> dry, Span<float> wet)
        {
            if (dry.Length != wet.Length) throw new ArgumentException("Signal lengths differ.");
            for (int i = 0; i < wet.Length; i++)
                wet[i] = mixSample(dry[i], wet[i]);
        }
    }

    private static (float[] Samples, int Lead, int Length, int Stride) Syllables(int rate, float amplitude, double gapSeconds)
    {
        int hop = Math.Max(1, (int)Math.Round(120.0 * rate / 22050));
        int Hops(double seconds) => (int)Math.Round(seconds * rate / hop) * hop;
        int lead = Hops(.45), length = Hops(.13), stride = length + Hops(gapSeconds);
        float[] samples = new float[lead + 5 * stride + lead];
        for (int word = 0; word < 5; word++)
            for (int i = 0; i < length; i++)
            {
                double t = i / (double)rate;
                double envelope = Math.Min(1, Math.Min(t / .012, (length - i) / (rate * .018)));
                samples[lead + word * stride + i] = (float)(amplitude * envelope *
                    (Math.Sin(2 * Math.PI * 181 * t) + .3 * Math.Sin(2 * Math.PI * 531 * t) + .17 * Math.Sin(2 * Math.PI * 1031 * t)));
            }
        return (samples, lead, length, stride);
    }

    private static double Power(float[] samples, int from, int to)
    {
        double energy = 0;
        for (int i = from; i < to; i++) energy += samples[i] * (double)samples[i];
        return energy / (to - from);
    }

    private static double Db(double power, double target) => 10 * Math.Log10(Math.Max(power, 1e-30) / Math.Max(target, 1e-30));
    private static double Median(List<double> values) { values.Sort(); return values[values.Count / 2]; }
    private static bool Same(ReadOnlySpan<float> a, ReadOnlySpan<float> b) => MemoryMarshal.AsBytes(a).SequenceEqual(MemoryMarshal.AsBytes(b));
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
