#nullable enable

using System;
using System.Collections.Generic;

namespace SynToolkit.Models.GpuTuning;

public enum GpuTuningSupportLevel
{
    TuningSupported,
    PartialSupport,
    MonitoringOnly,
}

public enum GpuHardwareClass
{
    Unknown,
    Integrated,
    Discrete,
}

public enum GpuFanMode
{
    Automatic,
    Manual,
    CustomCurve,
}

public enum GpuTunerPreset
{
    Quiet,
    Performance,
    Stock,
    Custom,
}

public sealed class GpuTuningControl
{
    public bool IsSupported { get; init; }
    public string LockReason { get; init; } = string.Empty;
    public double Min { get; init; }
    public double Max { get; init; }
    public double Step { get; init; } = 1;
    public double Value { get; init; }
    public double DefaultValue { get; init; }
    public string Unit { get; init; } = string.Empty;

    public static GpuTuningControl Locked(string reason) => new()
    {
        IsSupported = false,
        LockReason = reason,
    };
}

public sealed class GpuTuningLiveStats
{
    public string CoreClock { get; init; } = "—";
    public string MemoryClock { get; init; } = "—";
    public string Temperature { get; init; } = "—";
    public string Power { get; init; } = "—";
    public string Fan { get; init; } = "—";
}

public sealed class GpuTuningDevice
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Vendor { get; init; } = string.Empty;
    public GpuHardwareClass HardwareClass { get; init; }
    public GpuTuningSupportLevel SupportLevel { get; init; }
    public string SupportReason { get; init; } = string.Empty;
    public string ProviderKey { get; init; } = string.Empty;

    public bool IsDiscreteAmdOrNvidia =>
        HardwareClass == GpuHardwareClass.Discrete &&
        (Vendor.Equals("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
         Vendor.Equals("AMD", StringComparison.OrdinalIgnoreCase) ||
         ProviderKey.Equals("mock", StringComparison.OrdinalIgnoreCase));

    public bool CanWrite =>
        IsDiscreteAmdOrNvidia &&
        SupportLevel != GpuTuningSupportLevel.MonitoringOnly;
}

public sealed class GpuTuningSnapshot
{
    public GpuTuningDevice Device { get; init; } = new();
    public GpuTuningLiveStats Stats { get; init; } = new();
    public GpuTuningControl CoreClock { get; init; } = GpuTuningControl.Locked("Unavailable");
    public GpuTuningControl MemoryClock { get; init; } = GpuTuningControl.Locked("Unavailable");
    public GpuTuningControl PowerLimit { get; init; } = GpuTuningControl.Locked("Unavailable");
    public GpuTuningControl TemperatureTarget { get; init; } = GpuTuningControl.Locked("Unavailable");
    public GpuTuningControl FanSpeed { get; init; } = GpuTuningControl.Locked("Unavailable");
    public bool QuietPresetSupported { get; init; }
    public bool PerformancePresetSupported { get; init; }
    public string QuietPresetLockReason { get; init; } = string.Empty;
    public string PerformancePresetLockReason { get; init; } = string.Empty;
    public bool FanAutomaticSupported { get; init; }
    public bool FanManualSupported { get; init; }
    public bool FanCurveSupported { get; init; }
    public string FanCurveLockReason { get; init; } = string.Empty;
    public GpuFanMode CurrentFanMode { get; init; } = GpuFanMode.Automatic;
    public string ApiStatusMessage { get; init; } = string.Empty;
}

public sealed class GpuTuningApplyRequest
{
    public string DeviceId { get; init; } = string.Empty;
    public GpuTunerPreset Preset { get; init; } = GpuTunerPreset.Custom;
    public double? CoreClock { get; init; }
    public double? MemoryClock { get; init; }
    public double? PowerLimit { get; init; }
    public double? TemperatureTarget { get; init; }
    public double? FanSpeed { get; init; }
    public GpuFanMode FanMode { get; init; } = GpuFanMode.Automatic;
}

public sealed class GpuTuningWriteResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
    public IReadOnlyList<string> Failures { get; init; } = [];

    public static GpuTuningWriteResult Ok() => new() { Success = true };

    public static GpuTuningWriteResult Fail(string message, IReadOnlyList<string>? failures = null) => new()
    {
        Success = false,
        Message = message,
        Failures = failures ?? [],
    };
}

public sealed class GpuTuningSavedProfile
{
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public double? CoreClock { get; set; }
    public double? MemoryClock { get; set; }
    public double? PowerLimit { get; set; }
    public double? TemperatureTarget { get; set; }
    public double? FanSpeed { get; set; }
    public GpuFanMode FanMode { get; set; } = GpuFanMode.Automatic;
    public int TuningSchemaVersion { get; set; }
    public bool ApplyAtStartup { get; set; }
    public bool Kept { get; set; }
}

public sealed class GpuTuningPendingState
{
    public bool Pending { get; set; }
    public string DeviceId { get; set; } = string.Empty;
    public string ProviderKey { get; set; } = string.Empty;
    public GpuTuningApplyRequest? Previous { get; set; }
    public DateTimeOffset WrittenUtc { get; set; }
}
