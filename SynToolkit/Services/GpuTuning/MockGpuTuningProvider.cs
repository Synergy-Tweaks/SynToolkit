#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using SynToolkit.Models.GpuTuning;

namespace SynToolkit.Services.GpuTuning;

public sealed class MockGpuTuningProvider : IGpuTuningProvider
{
    private readonly string _mode;
    private GpuTuningApplyRequest _current;

    public MockGpuTuningProvider(string mode)
    {
        _mode = mode.Trim().ToLowerInvariant();
        _current = new GpuTuningApplyRequest
        {
            DeviceId = "mock:0",
            CoreClock = 0,
            MemoryClock = 0,
            PowerLimit = 100,
            TemperatureTarget = 83,
            FanSpeed = 40,
            FanMode = GpuFanMode.Automatic,
        };
    }

    public string ProviderKey => "mock";

    public static string? ReadModeFromCommandLine()
    {
        foreach (string argument in Environment.GetCommandLineArgs())
        {
            const string prefix = "--gpu-tuner-mock=";
            if (argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return argument[prefix.Length..];
            }
        }

        return null;
    }

    public Task<IReadOnlyList<GpuTuningDevice>> DiscoverAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<GpuTuningDevice>>([CreateDevice()]);

    public Task<GpuTuningSnapshot> ReadAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(CreateSnapshot());

    public Task<GpuTuningWriteResult> ApplyAsync(GpuTuningApplyRequest request, CancellationToken cancellationToken = default)
    {
        if (_mode == "monitoring")
        {
            return Task.FromResult(GpuTuningWriteResult.Fail("Mock GPU is in monitoring-only mode."));
        }

        _current = request;
        return Task.FromResult(GpuTuningWriteResult.Ok());
    }

    public Task<GpuTuningWriteResult> ResetToStockAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        _current = new GpuTuningApplyRequest
        {
            DeviceId = deviceId,
            CoreClock = 0,
            MemoryClock = 0,
            PowerLimit = 100,
            TemperatureTarget = 83,
            FanSpeed = 40,
            FanMode = GpuFanMode.Automatic,
        };
        return Task.FromResult(GpuTuningWriteResult.Ok());
    }

    public Task<GpuTuningApplyRequest?> CaptureCurrentAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult<GpuTuningApplyRequest?>(_current);

    private GpuTuningDevice CreateDevice()
    {
        GpuTuningSupportLevel level = _mode switch
        {
            "partial" => GpuTuningSupportLevel.PartialSupport,
            "monitoring" => GpuTuningSupportLevel.MonitoringOnly,
            _ => GpuTuningSupportLevel.TuningSupported,
        };

        return new GpuTuningDevice
        {
            Id = "mock:0",
            DisplayName = "Mock GPU Tuner Device",
            Vendor = "NVIDIA",
            HardwareClass = GpuHardwareClass.Discrete,
            SupportLevel = level,
            SupportReason = level == GpuTuningSupportLevel.MonitoringOnly
                ? "Mock monitoring-only mode."
                : string.Empty,
            ProviderKey = ProviderKey,
        };
    }

    private GpuTuningSnapshot CreateSnapshot()
    {
        GpuTuningDevice device = CreateDevice();
        bool monitoring = device.SupportLevel == GpuTuningSupportLevel.MonitoringOnly;
        bool partial = device.SupportLevel == GpuTuningSupportLevel.PartialSupport;
        string locked = "This mock control is locked for the selected support badge.";

        GpuTuningControl Supported(double min, double max, double value, double fallback, string unit) => new()
        {
            IsSupported = true,
            Min = min,
            Max = max,
            Step = 1,
            Value = value,
            DefaultValue = fallback,
            Unit = unit,
        };

        return new GpuTuningSnapshot
        {
            Device = device,
            Stats = new GpuTuningLiveStats
            {
                CoreClock = monitoring ? "—" : "1800 MHz",
                MemoryClock = monitoring ? "—" : "7000 MHz",
                Temperature = monitoring ? "—" : "62 °C",
                Power = monitoring ? "—" : "145 W",
                Fan = monitoring ? "—" : "1200 RPM",
            },
            CoreClock = monitoring ? GpuTuningControl.Locked(locked) : Supported(-200, 200, _current.CoreClock ?? 0, 0, "MHz"),
            MemoryClock = monitoring || partial ? GpuTuningControl.Locked(locked) : Supported(-500, 1500, _current.MemoryClock ?? 0, 0, "MHz"),
            PowerLimit = monitoring ? GpuTuningControl.Locked(locked) : Supported(50, 110, _current.PowerLimit ?? 100, 100, "%"),
            TemperatureTarget = monitoring || partial ? GpuTuningControl.Locked(locked) : Supported(65, 90, _current.TemperatureTarget ?? 83, 83, "°C"),
            FanSpeed = monitoring ? GpuTuningControl.Locked(locked) : Supported(0, 100, _current.FanSpeed ?? 40, 40, "%"),
            QuietPresetSupported = !monitoring,
            PerformancePresetSupported = !monitoring,
            QuietPresetLockReason = monitoring ? locked : string.Empty,
            PerformancePresetLockReason = monitoring ? locked : string.Empty,
            FanAutomaticSupported = !monitoring,
            FanManualSupported = !monitoring,
            FanCurveSupported = !monitoring && !partial,
            FanCurveLockReason = monitoring || partial ? locked : string.Empty,
            CurrentFanMode = _current.FanMode,
            ApiStatusMessage = $"Mock GPU tuner mode: {_mode}.",
        };
    }
}
