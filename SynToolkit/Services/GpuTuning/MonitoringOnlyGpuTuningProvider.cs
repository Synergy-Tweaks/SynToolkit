#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SynToolkit.Models.GpuDrivers;
using SynToolkit.Models.GpuTuning;
using SynToolkit.Services.GpuDrivers;

namespace SynToolkit.Services.GpuTuning;

public sealed class MonitoringOnlyGpuTuningProvider : IGpuTuningProvider
{
    private readonly IGpuDriverCatalogService _catalogService;
    private readonly HashSet<string> _claimedNames;

    public MonitoringOnlyGpuTuningProvider(IGpuDriverCatalogService catalogService, IEnumerable<string>? claimedNames = null)
    {
        _catalogService = catalogService;
        _claimedNames = new HashSet<string>(claimedNames ?? [], StringComparer.OrdinalIgnoreCase);
    }

    public string ProviderKey => "monitoring";

    internal string? NvidiaError { get; set; }
    internal string? AmdError { get; set; }

    public void SetClaimedNames(IEnumerable<string> names)
    {
        _claimedNames.Clear();
        foreach (string name in names)
        {
            _claimedNames.Add(name);
        }
    }

    public async Task<IReadOnlyList<GpuTuningDevice>> DiscoverAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<GpuDeviceInfo> devices = await _catalogService.GetGpuDevicesAsync().ConfigureAwait(false);
        return devices
            .Where(device => !_claimedNames.Contains(device.DisplayName) && !_claimedNames.Contains(device.Name))
            .Select(device => new GpuTuningDevice
            {
                Id = string.IsNullOrWhiteSpace(device.PnpDeviceId) ? device.DisplayName : device.PnpDeviceId,
                DisplayName = device.DisplayName,
                Vendor = device.IsNvidia ? "NVIDIA" : device.IsAmd ? "AMD" : device.IsIntel ? "Intel" : "Unknown",
                HardwareClass = GpuHardwareClass.Unknown,
                SupportLevel = GpuTuningSupportLevel.MonitoringOnly,
                SupportReason = device.IsIntel
                    ? GpuTuningCapabilityPolicy.IntelLockReason
                    : device.IsNvidia
                        ? NvidiaError ?? "NVAPI did not enumerate this GPU."
                        : device.IsAmd
                            ? AmdError ?? "ADLX did not enumerate this GPU."
                            : GpuTuningCapabilityPolicy.UnsupportedVendorLockReason,
                ProviderKey = ProviderKey,
            })
            .ToList();
    }

    public async Task<GpuTuningSnapshot> ReadAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<GpuTuningDevice> devices = await DiscoverAsync(cancellationToken).ConfigureAwait(false);
        GpuTuningDevice device = devices.FirstOrDefault(item => string.Equals(item.Id, deviceId, StringComparison.OrdinalIgnoreCase))
            ?? new GpuTuningDevice
            {
                Id = deviceId,
                DisplayName = deviceId,
                HardwareClass = GpuHardwareClass.Unknown,
                SupportLevel = GpuTuningSupportLevel.MonitoringOnly,
                SupportReason = "Monitoring-only fallback.",
                ProviderKey = ProviderKey,
            };

        return new GpuTuningSnapshot
        {
            Device = device,
            ApiStatusMessage = device.SupportReason,
            CoreClock = GpuTuningControl.Locked(device.SupportReason),
            MemoryClock = GpuTuningControl.Locked(device.SupportReason),
            PowerLimit = GpuTuningControl.Locked(device.SupportReason),
            TemperatureTarget = GpuTuningControl.Locked(device.SupportReason),
            FanSpeed = GpuTuningControl.Locked(device.SupportReason),
            QuietPresetLockReason = device.SupportReason,
            PerformancePresetLockReason = device.SupportReason,
            FanCurveLockReason = device.SupportReason,
        };
    }

    public Task<GpuTuningWriteResult> ApplyAsync(GpuTuningApplyRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(GpuTuningWriteResult.Fail("This GPU is in monitoring-only mode."));

    public Task<GpuTuningWriteResult> ResetToStockAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(GpuTuningWriteResult.Fail("This GPU is in monitoring-only mode."));

    public Task<GpuTuningApplyRequest?> CaptureCurrentAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult<GpuTuningApplyRequest?>(null);
}
