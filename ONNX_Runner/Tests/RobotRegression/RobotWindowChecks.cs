using System.Reflection;
using System.Runtime.InteropServices;
using ONNX_Runner.Services.Audio.Effects;

internal static class RobotWindowChecks
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Type Core = typeof(AudioEffectsEngine).Assembly.GetType(
        "ONNX_Runner.Services.Audio.Effects.RobotSpectralCore")!;
    private static readonly FieldInfo Window = Core.GetField("_window", Hidden)!;
    private static readonly FieldInfo Gain = Core.GetField("_gain", Hidden)!;
    private static readonly FieldInfo Cache = Core.GetField("Windows", BindingFlags.Static | BindingFlags.NonPublic)!;

    internal static void Run(Action<string, Action> check)
    {
        check("Cold Robot window publication is bounded and race-safe", () =>
        {
            const int count = 40;
            var cores = new object[count];
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
            {
                int size = 256 << (i % 5);
                int hop = size / (3 + i % 4);
                cores[i] = Create(hop, size);
                Verify(cores[i], hop, size);
            });
            for (int i = 5; i < count; i++)
            {
                Require(ReferenceEquals(Window.GetValue(cores[i]), Window.GetValue(cores[i % 5])), "Same-size requests do not share the published window.");
                RequireDistinctState(cores[i], cores[i % 5]);
            }
            var entries = (Array)Cache.GetValue(null)!;
            Require(entries.Length == 5 && entries.Cast<object?>().All(x => x != null), "Unexpected window cache capacity.");
        });

        foreach (int size in new[] { 256, 512, 1024, 2048, 4096 })
            check($"Robot window is reused with exact hop-specific gain: {size}", () =>
            {
                int hopA = size / 4, hopB = size / 3;
                object a = Create(hopA, size), b = Create(hopB, size);
                Verify(a, hopA, size);
                Verify(b, hopB, size);
                Require(ReferenceEquals(Window.GetValue(a), Window.GetValue(b)), "Changing the hop created a new window.");
                RequireDistinctState(a, b);
            });

        check("Non-Robot FFT sizes do not extend the shared window cache", () =>
        {
            var entries = (Array)Cache.GetValue(null)!;
            object?[] before = entries.Cast<object?>().ToArray();
            foreach (int size in new[] { 128, 8192 })
            {
                int hop = size / 4;
                object a = Create(hop, size), b = Create(hop, size);
                Verify(a, hop, size);
                Verify(b, hop, size);
                Require(!ReferenceEquals(Window.GetValue(a), Window.GetValue(b)), "Unexpected caching outside the supported Robot sizes.");
            }
            Require(before.SequenceEqual(entries.Cast<object?>(), ReferenceEqualityComparer.Instance), "Unsupported sizes modified the cache.");
        });
    }

    private static object Create(int hop, int size) => Activator.CreateInstance(Core, Hidden, null, [hop, size], null)!;

    private static void Verify(object core, int hop, int size)
    {
        var expected = new float[size];
        double step = 2 * Math.PI / (size - 1);
        for (int i = 0; i < size; i++)
            expected[i] = (float)(.5 * (1 - Math.Cos(i * step)));

        var window = (float[])Window.GetValue(core)!;
        Require(MemoryMarshal.AsBytes(expected.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(window.AsSpan())), "Cached window differs from the original coefficients.");
        float gain = 1 / (size * expected.Select(w => w * w).Sum() / hop);
        gain *= (float)Math.PI;
        gain *= size;
        Require(BitConverter.SingleToInt32Bits(gain) == BitConverter.SingleToInt32Bits((float)Gain.GetValue(core)!), "Cached window changed the original gain.");
    }

    private static void RequireDistinctState(object a, object b)
    {
        foreach (string field in new[] { "_delay", "_output", "_saved", "_time", "_spectrum", "_fft" })
        {
            FieldInfo state = Core.GetField(field, Hidden)!;
            Require(!ReferenceEquals(state.GetValue(a), state.GetValue(b)), $"Shared mutable Robot state: {field}.");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
