using System.Numerics;
using System.Reflection;
using ONNX_Runner.Services.Audio.Effects;

internal static class FmFirChecks
{
    private static readonly Func<float[], float[], int, float> Process =
        typeof(AudioEffectsEngine).Assembly.GetType("ONNX_Runner.Services.Audio.Effects.FmFir")!
            .GetMethod("Process", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<float[], float[], int, float>>();

    internal static void Run(Action<string, Action> check)
    {
        int[] rates = [8000, 11025, 16000, 22050, 24000, 44100, 48000, 96000, 192000];
        int[] lengths = rates.SelectMany(rate => new[]
        {
            2 * Math.Max(16, (int)Math.Round(rate * (128.0 / 22050))) + 1,
            2 * Math.Max(8, (int)Math.Round(rate * (64.0 / 22050))) + 1
        }).Append(33).Distinct().Order().ToArray();

        foreach (int length in lengths)
            check($"FM FIR retains the exact convolution at {length} taps", () =>
            {
                var random = new Random(4973 + length);
                float[] kernel = new float[length];
                for (int i = 0; i <= length / 2; i++)
                    kernel[i] = kernel[length - 1 - i] = (float)(random.NextDouble() * .2 - .1);
                float[] history = new float[2 * length + 37];
                for (int i = 0; i < history.Length; i++)
                    history[i] = (float)(random.NextDouble() * 2 - 1);
                history[0] = -0f;
                history[1] = float.Epsilon;
                history[2] = -float.Epsilon;
                int last = history.Length - length;
                foreach (int start in Enumerable.Range(0, 128).Select(_ => random.Next(last + 1)).Prepend(0).Append(last))
                {
                    float expected = Original(kernel, history, start);
                    float actual = Process(kernel, history, start);
                    if (BitConverter.SingleToInt32Bits(expected) != BitConverter.SingleToInt32Bits(actual))
                        throw new InvalidOperationException($"Convolution changed at offset {start}.");
                }
            });
    }

    private static float Original(float[] kernel, float[] history, int start)
    {
        if (!Vector.IsHardwareAccelerated)
        {
            int middle = kernel.Length / 2;
            float scalar = kernel[middle] * history[start + middle];
            for (int tap = 0; tap < middle; tap++)
                scalar += kernel[tap] * (history[start + tap] + history[start + kernel.Length - 1 - tap]);
            return scalar;
        }

        int i = 0;
        Vector<float> sum = Vector<float>.Zero;
        for (; i <= kernel.Length - Vector<float>.Count; i += Vector<float>.Count)
            sum += new Vector<float>(kernel, i) * new Vector<float>(history, start + i);
        float output = Vector.Sum(sum);
        for (; i < kernel.Length; i++) output += kernel[i] * history[start + i];
        return output;
    }
}
