using System.Globalization;
using ONNX_Runner.Models.Configuration;

namespace ONNX_Runner.Services.Infrastructure;

/// <summary>Reads hardware settings with startup fallbacks for request slot and queue values.</summary>
internal static class HardwareSettingsReader
{
    public static HardwareSettings Read(IConfiguration configuration, ILogger logger)
    {
        var defaults = new HardwareSettings();
        var section = configuration.GetSection(nameof(HardwareSettings));

        // Overlay the parsed integers before binding so an invalid limit cannot stop startup.
        using var resolved = new ConfigurationManager();
        resolved.AddConfiguration(section);
        resolved.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [nameof(HardwareSettings.PhonemizeSlots)] =
                ReadInteger(nameof(HardwareSettings.PhonemizeSlots), defaults.PhonemizeSlots),
            [nameof(HardwareSettings.PhonemizeQueueLimit)] =
                ReadInteger(nameof(HardwareSettings.PhonemizeQueueLimit), defaults.PhonemizeQueueLimit),
            [nameof(HardwareSettings.SynthesisQueueLimit)] =
                ReadInteger(nameof(HardwareSettings.SynthesisQueueLimit), defaults.SynthesisQueueLimit)
        });
        return resolved.Get<HardwareSettings>() ?? defaults;

        string ReadInteger(string name, int fallback)
        {
            var entry = section.GetSection(name);
            if (int.TryParse(entry.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                return value.ToString(CultureInfo.InvariantCulture);

            if (entry.Exists())
                logger.LogWarning("Invalid setting {Setting}. Using {Value}.", entry.Path, fallback);

            return fallback.ToString(CultureInfo.InvariantCulture);
        }
    }
}
