using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace ONNX_Runner.Services.Inference;

/// <summary>
/// Centralized startup diagnostics for ONNX Runtime execution devices.
/// This class only reports the device selected by an already-successful
/// session initialization path; it does not participate in provider routing.
/// </summary>
internal static partial class OnnxHardwareDiagnostics
{
    private static readonly HashSet<(string Provider, int DeviceId)> ReportedDevices = [];

    /// <summary>Logs component placement, including shared CPU details only on first use.</summary>
    public static void LogCpuDevice(ILogger logger, string component)
    {
        if (!logger.IsEnabled(LogLevel.Information)) return;
        if (!TryReportDevice("CPU", -1))
        {
            LogCpuLoadedBrief(logger, component);
            return;
        }
        LogCpuLoaded(
            logger,
            component,
            RuntimeInformation.ProcessArchitecture,
            Environment.ProcessorCount);
    }

    /// <summary>Logs a loaded DirectML adapter, retaining its index when optional device metadata is unavailable.</summary>
    public static void LogDirectMlDevice(ILogger logger, string component, int adapterIndex)
    {
        if (!logger.IsEnabled(LogLevel.Information)) return;
        if (TryGetDxgiAdapter(adapterIndex, out var hardwareDevice))
        {
            LogGpuDevice(
                logger,
                component,
                "DirectML",
                adapterIndex,
                hardwareDevice.Vendor,
                hardwareDevice.DeviceId);
            return;
        }

        // Session creation already succeeded with this DirectML adapter index.
        // Hardware metadata is diagnostic only, so never fail startup if ORT
        // cannot expose the matching DXGI device details.
        LogGpuDevice(logger, component, "DirectML", adapterIndex, null, null);
    }

    /// <summary>Logs a loaded CUDA device using its provider ordinal and available hardware metadata.</summary>
    public static void LogCudaDevice(ILogger logger, string component, int deviceId)
    {
        if (!logger.IsEnabled(LogLevel.Information)) return;
        if (TryGetCudaDevice(deviceId, out var epDevice))
        {
            LogGpuDevice(
                logger,
                component,
                "CUDA",
                deviceId,
                epDevice.HardwareDevice.Vendor,
                epDevice.HardwareDevice.DeviceId);
            return;
        }

        // CUDA's deviceId is the actual CUDA ordinal passed to the provider.
        // Some ONNX Runtime builds do not expose a matching OrtEpDevice entry,
        // so keep the ordinal instead of guessing physical-device metadata.
        LogGpuDevice(logger, component, "CUDA", deviceId, null, null);
    }

    /// <summary>Logs a loaded WebGPU adapter, using Linux PCI data when ONNX Runtime omits its vendor.</summary>
    public static void LogWebGpuDevice(
        ILogger logger,
        string component,
        int adapterIndex,
        OrtEpDevice epDevice)
    {
        if (!logger.IsEnabled(LogLevel.Information)) return;
        OrtHardwareDevice hardwareDevice = epDevice.HardwareDevice;
        string vendor = hardwareDevice.Vendor;

        if (string.IsNullOrWhiteSpace(vendor))
        {
            vendor = TryGetLinuxPciVendor(hardwareDevice.DeviceId) ?? "Unknown";
        }

        LogGpuDevice(
            logger,
            component,
            "WebGPU",
            adapterIndex,
            vendor,
            hardwareDevice.DeviceId);
    }

    // Provider ordinals identify routes; equal PCI model IDs do not identify the same physical adapter.
    private static bool TryReportDevice(string provider, int deviceId)
    {
        lock (ReportedDevices) return ReportedDevices.Add((provider, deviceId));
    }

    private static void LogGpuDevice(ILogger logger, string component, string provider, int deviceId,
        string? vendor, uint? hardwareDeviceId)
    {
        if (hardwareDeviceId is null || !TryReportDevice(provider, deviceId))
        {
            LogGpuLoadedBrief(logger, component, provider, deviceId);
            return;
        }
        LogGpuLoadedWithMetadata(logger, component, provider, deviceId,
            string.IsNullOrWhiteSpace(vendor) ? "Unknown" : vendor, hardwareDeviceId.Value);
    }

    /// <summary>Looks up an unambiguous Linux PCI vendor for a hardware device ID; returns null when unavailable.</summary>
    private static string? TryGetLinuxPciVendor(uint deviceId)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        const string pciDevicesPath = "/sys/bus/pci/devices";

        if (!Directory.Exists(pciDevicesPath))
        {
            return null;
        }

        uint? matchedVendorId = null;

        try
        {
            foreach (string path in Directory.EnumerateDirectories(pciDevicesPath))
            {
                if (!TryReadPciHex(Path.Combine(path, "class"), out uint classCode) ||
                    classCode >> 16 != 0x03 ||
                    !TryReadPciHex(Path.Combine(path, "device"), out uint pciDeviceId) ||
                    pciDeviceId != deviceId ||
                    !TryReadPciHex(Path.Combine(path, "vendor"), out uint vendorId))
                {
                    continue;
                }

                if (matchedVendorId is not null && matchedVendorId != vendorId)
                {
                    return null;
                }

                matchedVendorId = vendorId;
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        return matchedVendorId switch
        {
            0x1002 => "AMD",
            0x10DE => "NVIDIA",
            0x8086 => "Intel",
            uint value => $"PCI vendor 0x{value:X4}",
            _ => null
        };
    }

    /// <summary>Reads a hexadecimal PCI attribute from sysfs into an unsigned integer.</summary>
    private static bool TryReadPciHex(string path, out uint value)
    {
        value = default;

        if (!File.Exists(path))
        {
            return false;
        }

        string content = File.ReadAllText(path).Trim();

        return content.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(
                content.AsSpan(2),
                NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture,
                out value);
    }

    /// <summary>Finds ONNX Runtime GPU metadata matching a DirectML DXGI adapter index.</summary>
    private static bool TryGetDxgiAdapter(int adapterIndex, out OrtHardwareDevice hardwareDevice)
    {
        // Use GetEpDevices() instead of GetHardwareDevices(). GetEpDevices() is
        // available in the ONNX Runtime version used by Tsubaki and still exposes
        // the associated OrtHardwareDevice, including DXGI metadata on Windows.
        foreach (var epDevice in OrtEnv.Instance().GetEpDevices())
        {
            OrtHardwareDevice device = epDevice.HardwareDevice;

            if (device.Type != OrtHardwareDeviceType.GPU)
            {
                continue;
            }

            if (!device.Metadata.Entries.TryGetValue("DxgiAdapterNumber", out string? adapterNumberText))
            {
                continue;
            }

            if (!int.TryParse(
                adapterNumberText,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int dxgiAdapterIndex))
            {
                continue;
            }

            if (dxgiAdapterIndex != adapterIndex)
            {
                continue;
            }

            hardwareDevice = device;
            return true;
        }

        hardwareDevice = null!;
        return false;
    }

    /// <summary>Finds the CUDA provider device matching an ordinal, allowing a sole candidate when metadata is absent.</summary>
    private static bool TryGetCudaDevice(int deviceId, out OrtEpDevice epDevice)
    {
        OrtEpDevice? onlyCudaDevice = null;
        int cudaDeviceCount = 0;

        foreach (var device in OrtEnv.Instance().GetEpDevices())
        {
            if (!string.Equals(
                device.EpName,
                "CUDAExecutionProvider",
                StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            cudaDeviceCount++;
            onlyCudaDevice = device;

            if (!TryGetCudaOrdinal(device, out int cudaOrdinal))
            {
                continue;
            }

            if (cudaOrdinal != deviceId)
            {
                continue;
            }

            epDevice = device;
            return true;
        }

        // If ORT exposes exactly one CUDA device but omits the explicit ordinal,
        // CUDA device 0 is unambiguous.
        if (deviceId == 0 && cudaDeviceCount == 1 && onlyCudaDevice != null)
        {
            epDevice = onlyCudaDevice;
            return true;
        }

        epDevice = null!;
        return false;
    }

    /// <summary>Reads the CUDA ordinal from either supported provider option spelling.</summary>
    private static bool TryGetCudaOrdinal(OrtEpDevice device, out int deviceId)
    {
        IReadOnlyDictionary<string, string> entries = device.EpOptions.Entries;

        if (!entries.TryGetValue("device_id", out string? deviceIdText) &&
            !entries.TryGetValue("deviceId", out deviceIdText))
        {
            deviceId = default;
            return false;
        }

        return int.TryParse(
            deviceIdText,
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out deviceId);
    }

    /// <summary>Emits shared CPU details with the first loaded component.</summary>
#if USE_CUDA || USE_DML || USE_WEBGPU
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[HARDWARE] {Component} loaded on CPU (Architecture: {Architecture}, Logical Processors: {LogicalProcessors}).")]
#else
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[HARDWARE] {Component} loaded on CPU (CPU-only build, Architecture: {Architecture}, Logical Processors: {LogicalProcessors}).")]
#endif
    private static partial void LogCpuLoaded(
        ILogger logger,
        string component,
        Architecture architecture,
        int logicalProcessors);

    /// <summary>Emits CPU placement without repeating machine details.</summary>
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[HARDWARE] {Component} loaded on CPU.")]
    private static partial void LogCpuLoadedBrief(ILogger logger, string component);

    /// <summary>Emits GPU placement and the device's first available hardware details.</summary>
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[HARDWARE] {Component} loaded on GPU ({Provider}:{DeviceId}, Vendor: {Vendor}, Hardware ID: 0x{HardwareDeviceId:X4}).")]
    private static partial void LogGpuLoadedWithMetadata(
        ILogger logger,
        string component,
        string provider,
        int deviceId,
        string vendor,
        uint hardwareDeviceId);

    /// <summary>Retains provider and adapter identity for each component without duplicate hardware details.</summary>
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[HARDWARE] {Component} loaded on GPU ({Provider}:{DeviceId}).")]
    private static partial void LogGpuLoadedBrief(
        ILogger logger,
        string component,
        string provider,
        int deviceId);
}
