using ONNX_Runner.Models.Configuration;

namespace ONNX_Runner.Services.Inference;

/// <summary>Resolves hardware budgets when request gates and inference services are created.</summary>
internal static class InferenceConcurrencyLimits
{
    public static int ForBackend(bool usingGpu, int capacity, HardwareSettings hardware, OnnxSettings onnx,
        int logicalProcessors)
        => Math.Min(capacity, usingGpu
            ? Math.Max(1, hardware.MaxConcurrentGpuRequests)
            : CpuRequests(hardware.MaxConcurrentCpuRequests, onnx.Cpu.IntraOpNumThreads, logicalProcessors));

    public static int CpuIntraThreads(int configured, int logicalProcessors)
        => configured > 0 ? Math.Clamp(configured, 1, logicalProcessors) : logicalProcessors;

    public static int CpuRequests(int configured, int intraThreads, int logicalProcessors)
        => configured > 0
            ? Math.Clamp(configured, 1, logicalProcessors)
            : Math.Max(1, logicalProcessors / CpuIntraThreads(intraThreads, logicalProcessors));
}
