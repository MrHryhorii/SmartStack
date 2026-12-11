namespace ONNX_Runner.Services.Inference;

/// <summary>Resolves the CPU budget once when request gates and inference services are created.</summary>
internal static class InferenceConcurrencyLimits
{
    public static int CpuIntraThreads(int configured, int logicalProcessors)
        => configured > 0 ? Math.Clamp(configured, 1, logicalProcessors) : logicalProcessors;

    public static int CpuRequests(int configured, int intraThreads, int logicalProcessors)
        => configured > 0
            ? Math.Clamp(configured, 1, logicalProcessors)
            : Math.Max(1, logicalProcessors / CpuIntraThreads(intraThreads, logicalProcessors));
}
