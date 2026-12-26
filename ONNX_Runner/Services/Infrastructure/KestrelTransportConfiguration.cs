namespace ONNX_Runner.Services.Infrastructure;

internal static class KestrelTransportConfiguration
{
    internal const string InlineCompletionsVariable = "DOTNET_SYSTEM_NET_SOCKETS_INLINE_COMPLETIONS";

    internal static void Apply(WebApplicationBuilder builder)
    {
        var settings = builder.Configuration.GetSection("Kestrel");
        // The socket runtime caches this variable when its I/O engine is initialized.
        // An explicitly supplied process environment variable takes precedence.
        if (settings.GetValue<bool?>("SocketInlineCompletions") is bool inlineCompletions &&
            Environment.GetEnvironmentVariable(InlineCompletionsVariable) == null)
            Environment.SetEnvironmentVariable(InlineCompletionsVariable, inlineCompletions ? "1" : "0");

        if (settings.GetValue<bool?>("UnsafePreferInlineScheduling") is bool inlineScheduling)
            builder.WebHost.UseSockets(options => options.UnsafePreferInlineScheduling = inlineScheduling);
    }
}
