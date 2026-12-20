using System.Threading.RateLimiting;

namespace ONNX_Runner.Services.Infrastructure;

/// <summary>Creates the shared admission policy for endpoint work slots and waiting requests.</summary>
internal static class RequestWorkLimiter
{
    public static ConcurrencyLimiter Create(int slots, int queueLimit) => new(new ConcurrencyLimiterOptions
    {
        PermitLimit = Math.Max(1, slots),
        // The limiter allocates queue storage as requests arrive. Use its largest limit when no cap is configured.
        QueueLimit = queueLimit > 0 ? queueLimit : int.MaxValue,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst
    });
}
