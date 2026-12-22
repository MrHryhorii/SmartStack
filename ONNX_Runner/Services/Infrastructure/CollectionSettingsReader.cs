using Microsoft.Extensions.Configuration;
using ONNX_Runner.Models.Configuration;

namespace ONNX_Runner.Services.Infrastructure;

/// <summary>Reads settings whose configured collections replace, rather than extend, their defaults.</summary>
public static class CollectionSettingsReader
{
    public static CorsSettings ReadCors(IConfiguration configuration)
    {
        var section = configuration.GetSection(nameof(CorsSettings));
        var settings = new CorsSettings();
        if (HasKey(section, nameof(CorsSettings.AllowedOrigins))) settings.AllowedOrigins = [];
        section.Bind(settings);
        settings.AllowedOrigins ??= [];
        return settings;
    }

    public static PhonemizerSettings ReadPhonemizer(IConfiguration configuration)
    {
        var section = configuration.GetSection(nameof(PhonemizerSettings));
        var settings = new PhonemizerSettings();
        if (HasKey(section, nameof(PhonemizerSettings.SupportedLanguages))) settings.SupportedLanguages = [];
        section.Bind(settings);
        settings.SupportedLanguages ??= [];
        return settings;
    }

    // GetChildren also distinguishes explicitly empty or null collections from missing keys.
    private static bool HasKey(IConfiguration section, string key) =>
        section.GetChildren().Any(child => child.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
}
