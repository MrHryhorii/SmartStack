using Microsoft.AspNetCore.Mvc;
using ONNX_Runner.Models.Requests;
using ONNX_Runner.Services;
using ONNX_Runner.Services.Infrastructure;

namespace ONNX_Runner.Endpoints;
/// <summary>
/// Thin HTTP endpoint handlers. Each one only validates the wire-specific request shape,
/// adapts it into a SynthesisRequest, and delegates the actual work to
/// SpeechSynthesisService — which is where admission, streaming, and generation
/// pipeline all live, shared across every endpoint. New external API shapes should follow
/// the same two-line pattern: adapt, then delegate. Never call the service's internals
/// directly from here, and never duplicate the admission or generation logic in a new handler.
/// </summary>
public static class SpeechEndpoint
{
    /// <summary>Registers both speech API routes and their request contracts.</summary>
    public static void MapRoutes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/v1/audio/speech", HandleOpenAiHttpRequest)
            .Accepts<OpenAiSpeechRequest>("application/json")
            .WithName("GetSpeech")
            .RequireRateLimiting("ip_limit");
        endpoints.MapPost("/tsbk/audio/speech", HandleTsubakiHttpRequest)
            .Accepts<TsubakiSpeechRequest>("application/json")
            .WithName("GetSpeechExtended")
            .RequireRateLimiting("ip_limit");
    }

    /// <summary>Reads optional OpenAI controls tolerantly while requiring a usable input body.</summary>
    public static async Task<IResult> HandleOpenAiHttpRequest(HttpContext context,
        SpeechSynthesisService synthesisService, ResponseFormatDefaults responseFormats,
        CancellationToken cancellationToken)
    {
        var (request, error) = await SpeechRequestJson.ReadAsync<OpenAiSpeechRequest>(context.Request, cancellationToken);
        return error ?? await HandleOpenAiRequest(context, request!, synthesisService, responseFormats, cancellationToken);
    }

    /// <summary>Reads optional Tsubaki controls tolerantly without discarding other valid fields.</summary>
    public static async Task<IResult> HandleTsubakiHttpRequest(HttpContext context,
        SpeechSynthesisService synthesisService, ResponseFormatDefaults responseFormats,
        CancellationToken cancellationToken)
    {
        var (request, error) = await SpeechRequestJson.ReadAsync<TsubakiSpeechRequest>(context.Request, cancellationToken);
        return error ?? await HandleTsubakiRequest(context, request!, synthesisService, responseFormats, cancellationToken);
    }

    /// <summary>Validates an OpenAI speech request and delegates synthesis with the client cancellation token.</summary>
    public static async Task<IResult> HandleOpenAiRequest(
        HttpContext httpContext,
        [FromBody] OpenAiSpeechRequest request,
        [FromServices] SpeechSynthesisService synthesisService,
        [FromServices] ResponseFormatDefaults responseFormats,
        CancellationToken cancellationToken)
    {
        // =================================================================
        // REQUEST VALIDATION
        // =================================================================
        if (string.IsNullOrWhiteSpace(request.Input))
            return Results.BadRequest(new { error = "Input text cannot be empty." });
        var (synthesisRequest, validationError) =
            OpenAiRequestAdapter.ToSynthesisRequest(request, responseFormats.Format);

        if (validationError != null)
            return Results.BadRequest(new { error = validationError });

        return await synthesisService.SynthesizeAsync(
            synthesisRequest!,
            httpContext,
            cancellationToken);
    }
    /// <summary>Validates a Tsubaki speech request and delegates synthesis with its optional engine controls.</summary>
    public static async Task<IResult> HandleTsubakiRequest(
        HttpContext httpContext,
        [FromBody] TsubakiSpeechRequest request,
        [FromServices] SpeechSynthesisService synthesisService,
        [FromServices] ResponseFormatDefaults responseFormats,
        CancellationToken cancellationToken)
    {
        // =================================================================
        // REQUEST VALIDATION
        // =================================================================
        if (string.IsNullOrWhiteSpace(request.Input))
            return Results.BadRequest(new { error = "Input text cannot be empty." });
        var (synthesisRequest, validationError) =
            TsubakiRequestAdapter.ToSynthesisRequest(request, responseFormats.Format);

        if (validationError != null)
            return Results.BadRequest(new { error = validationError });

        return await synthesisService.SynthesizeAsync(
            synthesisRequest!,
            httpContext,
            cancellationToken);
    }
}
