using ONNX_Runner.Services.Text.Phonemization;
using Microsoft.AspNetCore.Mvc;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Requests;
using ONNX_Runner.Services;
using ONNX_Runner.Services.Text;
using System.Threading.RateLimiting;

namespace ONNX_Runner.Endpoints;

/// <summary>
/// Handles isolated text-to-phoneme conversion requests.
/// This is highly useful for client-side debugging, caching phonemes, 
/// or verifying how the language detection and pronunciation rules handle specific words.
/// </summary>
public static class PhonemizeEndpoint
{
    private const int MaxQueuedRequests = 16;

    internal static ConcurrencyLimiter CreateWorkLimiter(int slots) => new(new ConcurrencyLimiterOptions
    {
        PermitLimit = Math.Max(1, slots),
        QueueLimit = MaxQueuedRequests,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst
    });

    /// <summary>Acquires a work slot before the endpoint schedules phonemization.</summary>
    internal static async ValueTask<object?> LimitConcurrentRequests(ConcurrencyLimiter limiter,
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        using var lease = await limiter.AcquireAsync(cancellationToken: context.HttpContext.RequestAborted);
        if (!lease.IsAcquired) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        return await next(context);
    }

    /// <summary>Validates and limits input, then returns the processed text and its phonemes without generating audio.</summary>
    public static async Task<IResult> HandlePhonemizeRequest(
        [FromBody] PhonemizeRequest request,
        [FromServices] UnifiedPhonemizer unifiedPhonemizer,
        [FromServices] ApiSettings apiSettings,
        [FromServices] TextChunker textChunker,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // =================================================================
        // REQUEST VALIDATION
        // =================================================================
        if (string.IsNullOrWhiteSpace(request.Input))
            return Results.BadRequest(new { error = "Input text cannot be empty." });

        // =================================================================
        // TEXT LENGTH LIMITATION (RESOURCE PROTECTION)
        // =================================================================
        // Apply the configured input length limit before language analysis and phonemization.
        request.Input = textChunker.TruncateInput(request.Input, apiSettings.MaxTextLength);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.Input))
            return Results.BadRequest(new { error = "Input text is empty after applying MaxTextLength." });

        try
        {
            // =================================================================
            // CPU-BOUND TASK OFFLOADING
            // =================================================================
            // Execute CPU-bound analysis and native phonemization on the thread pool.
            string phonemes = await Task.Run(
                () => unifiedPhonemizer.GetPhonemes(request.Input, null, cancellationToken), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            return Results.Ok(new { text = request.Input, phonemes });
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Catch any unexpected parsing or dictionary mapping errors and return a clean HTTP 500
            return Results.Problem(detail: ex.Message, statusCode: 500);
        }
    }
}
