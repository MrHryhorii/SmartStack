using System.Reflection;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Services.Audio;
using ONNX_Runner.Services.Audio.Effects;

internal static class CompactModulationDelayChecks
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly FieldInfo EngineDelay = typeof(AudioEffectsEngine).GetField("_delay", Hidden)!;
    private static readonly FieldInfo History = typeof(DelayBuffer).GetField("_buf", Hidden)!;
    private static readonly ConstructorInfo CompactConstructor = typeof(DelayBuffer).GetConstructor(
        Hidden, null, [typeof(int), typeof(int)], null)!;

    internal static void Run(Action<string, Action> check)
    {
        foreach (var (capacity, clock) in new[] { (16, 4096), (64, 4096), (128, 4096), (1024, 8192), (2048, 8192), (8192, 8192) })
            check($"Compact delay retains exact fractional interpolation: {capacity}/{clock}", () =>
            {
                var compact = (DelayBuffer)CompactConstructor.Invoke([capacity, clock]);
                var full = new DelayBuffer(clock);
                var random = new Random(71239);
                Require(Size(compact) == capacity, "Unexpected history capacity.");
                for (int i = 0; i < 3 * clock + 17; i++)
                {
                    float delay = random.NextSingle() * (capacity - 2);
                    Require(Same(full.Read(delay), compact.Read(delay)), "Read-before-write changed interpolation.");
                    float sample = i % 19 == 0 ? 0f : 2f * random.NextSingle() - 1f;
                    full.Write(sample);
                    compact.Write(sample);
                    Require(Same(full.Read(delay), compact.Read(delay)), "Write-before-read changed interpolation.");
                }
                full.Clear();
                compact.Clear();
                for (int i = 0; i < clock + 7; i++)
                {
                    float delay = random.NextSingle() * (capacity - 2);
                    Require(Same(full.Read(delay), compact.Read(delay)), "Reset changed interpolation.");
                    float sample = 2f * random.NextSingle() - 1f;
                    full.Write(sample);
                    compact.Write(sample);
                }
            });

        foreach (var (rate, flanger, chorus, tape) in new[]
        {
            (8000, 64, 512, 4096), (11025, 64, 512, 4096), (16000, 128, 1024, 4096),
            (22050, 128, 1024, 4096), (24000, 128, 1024, 4096), (44100, 256, 2048, 4096),
            (48000, 256, 2048, 4096), (96000, 512, 4096, 4096), (192000, 1024, 8192, 8192)
        })
        {
            check($"Modulation retains only its required history: {rate}", () =>
            {
                using var engine = new AudioEffectsEngine(new(), rate);
                engine.ApplyEffect([.1f], VoiceEffectType.Flanger, 0f);
                Require(EngineDelay.GetValue(engine) == null, "Bypass allocated a history.");
                engine.ApplyEffect(Span<float>.Empty, VoiceEffectType.Flanger, .5f);
                var small = GetDelay(engine);
                Require(Size(small) == flanger, "Flanger history is not compact.");
                engine.ApplyEffect([.1f], VoiceEffectType.Flanger, 1f);
                Require(ReferenceEquals(small, GetDelay(engine)), "Changing intensity replaced the history.");
                engine.Reset(9157);
                engine.ApplyEffect([.1f], VoiceEffectType.Flanger, .5f);
                Require(ReferenceEquals(small, GetDelay(engine)), "Reset replaced the history.");

                engine.ApplyEffect([.1f], VoiceEffectType.Chorus, 1f);
                var medium = GetDelay(engine);
                Require(Size(medium) == chorus, "Chorus history did not grow to its required length.");
                engine.ApplyEffect([.1f], VoiceEffectType.Flanger, .5f);
                Require(ReferenceEquals(medium, GetDelay(engine)), "A smaller effect discarded a reusable history.");

                engine.ApplyEffect([.1f], VoiceEffectType.LoFiTape, .5f);
                var large = GetDelay(engine);
                Require(Size(large) == tape, "Tape history capacity changed.");
                engine.ApplyEffect([.1f], VoiceEffectType.Chorus, .5f);
                Require(ReferenceEquals(large, GetDelay(engine)), "A larger history was not reused.");
            });

            check($"Fresh chorus does not allocate the tape-sized history: {rate}", () =>
            {
                using var a = new AudioEffectsEngine(new(), rate);
                using var b = new AudioEffectsEngine(new(), rate);
                a.ApplyEffect([.1f], VoiceEffectType.Chorus, .5f);
                b.ApplyEffect([.1f], VoiceEffectType.Chorus, .5f);
                Require(Size(GetDelay(a)) == chorus && Size(GetDelay(b)) == chorus, "Unexpected chorus history.");
                Require(!ReferenceEquals(GetDelay(a), GetDelay(b)), "Independent engines share delay state.");
            });
        }
    }

    private static DelayBuffer GetDelay(AudioEffectsEngine engine) => (DelayBuffer)EngineDelay.GetValue(engine)!;
    private static int Size(DelayBuffer delay) => ((float[])History.GetValue(delay)!).Length;
    private static bool Same(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
