using ONNX_Runner.Models.Audio;
using ONNX_Runner.Models.Configuration;

namespace ONNX_Runner.Services.Infrastructure;

/// <summary>Captures the available response default once, without changing explicit client selections.</summary>
public sealed class ResponseFormatDefaults
{
    public AudioFormat Format { get; } = AudioFormat.Wav;
    public string? Warning { get; }

    public ResponseFormatDefaults(ApiSettings settings, NativeAudioDependencies dependencies)
    {
        if (!AudioFormatParser.TryParse(settings.DefaultResponseFormat, out AudioFormat requested))
        {
            Warning = $"Invalid ApiSettings.DefaultResponseFormat '{settings.DefaultResponseFormat}'. Using WAV.";
            return;
        }

        if (!dependencies.IsFormatAvailable(requested))
        {
            Warning = $"Default response format '{AudioFormatParser.GetName(requested)}' is unavailable. Using WAV.";
            return;
        }

        Format = requested;
    }
}
