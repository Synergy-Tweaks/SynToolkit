#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SynToolkit.Models.GpuTuning;
using SynToolkit.Services.GpuDrivers;

namespace SynToolkit.Services.GpuTuning;

public sealed class GpuTuningSession : IDisposable
{
    private readonly NvidiaGpuTuningProvider _nvidia = new();
    private readonly AdlGpuTuningProvider _adl = new();
    private readonly AmdGpuTuningProvider _amd = new();
    private readonly MonitoringOnlyGpuTuningProvider _monitoring;
    private readonly MockGpuTuningProvider? _mock;
    private readonly GpuTuningSafetyStore _safetyStore;
    private readonly Dictionary<string, IGpuTuningProvider> _providersByDevice = new(StringComparer.OrdinalIgnoreCase);

    public GpuTuningSession(IGpuDriverCatalogService catalogService, GpuTuningSafetyStore safetyStore)
    {
        _monitoring = new MonitoringOnlyGpuTuningProvider(catalogService);
        _safetyStore = safetyStore;
        string? mockMode = MockGpuTuningProvider.ReadModeFromCommandLine();
        if (!string.IsNullOrWhiteSpace(mockMode))
        {
            _mock = new MockGpuTuningProvider(mockMode);
        }
    }

    public bool IsLaptop { get; } = GpuTunerLaptopDetector.IsLaptop();

    public GpuTuningSafetyStore SafetyStore => _safetyStore;

    public async Task<IReadOnlyList<GpuTuningDevice>> DiscoverAsync(CancellationToken cancellationToken = default)
    {
        _providersByDevice.Clear();
        if (_mock is not null)
        {
            IReadOnlyList<GpuTuningDevice> mockDevices = await _mock.DiscoverAsync(cancellationToken).ConfigureAwait(false);
            foreach (GpuTuningDevice device in mockDevices)
            {
                _providersByDevice[device.Id] = _mock;
            }

            if (_safetyStore.ReadPending() is null)
            {
                await CaptureStockBaselinesAsync(mockDevices, cancellationToken).ConfigureAwait(false);
            }

            return mockDevices;
        }

        List<GpuTuningDevice> devices = [];
        try
        {
            devices.AddRange(await _nvidia.DiscoverAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, "[GPU Tuner] NVIDIA discovery failed.");
        }

        try
        {
            devices.AddRange(await _amd.DiscoverAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, "[GPU Tuner] AMD discovery failed.");
        }

        // Keep writable ADLX devices preferred. Never route a saved ADLX profile to ADL.
        if (!devices.Any(d => d.ProviderKey == "amd") || devices.Any(d => d.ProviderKey == "amd" && !d.CanWrite))
        {
            var legacy = await _adl.DiscoverAsync(cancellationToken).ConfigureAwait(false);
            foreach (var adapter in legacy)
            {
                bool SameGpu(GpuTuningDevice d) => d.ProviderKey == "amd" &&
                    string.Equals(d.DisplayName, adapter.DisplayName, StringComparison.OrdinalIgnoreCase);
                if (devices.Any(d => SameGpu(d) && (d.CanWrite || !adapter.CanWrite))) continue;
                devices.RemoveAll(SameGpu);
                devices.Add(adapter);
            }
        }

        foreach (GpuTuningDevice device in devices)
        {
            _providersByDevice[device.Id] = device.ProviderKey switch
            {
                "nvidia" => _nvidia,
                "adl" => _adl,
                _ => _amd,
            };
        }

        _monitoring.NvidiaError = _nvidia.InitializationError;
        _monitoring.AmdError = _adl.InitializationError is string error
            ? $"{_amd.InitializationError} ADL fallback: {error}".Trim()
            : _amd.InitializationError;
        _monitoring.SetClaimedNames(devices.Select(device => device.DisplayName));
        try
        {
            IReadOnlyList<GpuTuningDevice> fallback = await _monitoring.DiscoverAsync(cancellationToken).ConfigureAwait(false);
            foreach (GpuTuningDevice device in fallback)
            {
                if (_providersByDevice.ContainsKey(device.Id))
                {
                    continue;
                }

                devices.Add(device);
                _providersByDevice[device.Id] = _monitoring;
            }
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, "[GPU Tuner] Monitoring-only discovery failed.");
        }

        List<GpuTuningDevice> discovered = devices
            .OrderByDescending(GpuTuningCapabilityPolicy.CanWrite)
            .ThenByDescending(GpuTuningCapabilityPolicy.IsDiscreteAmdOrNvidia)
            .ThenBy(device => device.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (_safetyStore.ReadPending() is null)
        {
            await CaptureStockBaselinesAsync(discovered, cancellationToken).ConfigureAwait(false);
        }

        return discovered;
    }

    public Task<GpuTuningSnapshot> ReadAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Resolve(deviceId).ReadAsync(deviceId, cancellationToken);

    public async Task<GpuTuningWriteResult> ApplyWithSafetyAsync(GpuTuningApplyRequest request, CancellationToken cancellationToken = default)
    {
        GpuTuningWriteResult? blocked = await RejectIfNotWritableAsync(request.DeviceId, cancellationToken).ConfigureAwait(false);
        if (blocked is not null)
        {
            return blocked;
        }

        IGpuTuningProvider provider = Resolve(request.DeviceId);
        GpuTuningApplyRequest? previous = await provider.CaptureCurrentAsync(request.DeviceId, cancellationToken).ConfigureAwait(false);
        if ((provider == _amd || provider == _adl || provider == _nvidia) && !GpuTuningAdmin.IsAdministrator())
            return GpuTuningWriteResult.Fail(GpuTuningAdmin.AdminRequiredMessage);
        if ((provider == _amd || provider == _adl || provider == _nvidia) && previous is null)
            return GpuTuningWriteResult.Fail("Could not capture GPU settings for rollback.");

        _safetyStore.WritePending(new GpuTuningPendingState
        {
            DeviceId = request.DeviceId,
            ProviderKey = provider.ProviderKey,
            Previous = previous,
        });

        GpuTuningWriteResult result = await provider.ApplyAsync(request, cancellationToken).ConfigureAwait(false);
        if (!result.Success)
        {
            var rollback = previous is not null
                ? await provider.ApplyAsync(previous, CancellationToken.None).ConfigureAwait(false)
                : await provider.ResetToStockAsync(request.DeviceId, CancellationToken.None).ConfigureAwait(false);
            if (!rollback.Success)
                return GpuTuningWriteResult.Fail($"{result.Message} Rollback failed: {rollback.Message}");

            _safetyStore.ClearPending();
        }

        return result;
    }

    public async Task<GpuTuningWriteResult> KeepAsync(GpuTuningSavedProfile? profile)
    {
        _safetyStore.ClearPending();
        if (profile is not null)
        {
            profile.Kept = true;
            _safetyStore.SaveProfile(profile);
        }

        await Task.CompletedTask.ConfigureAwait(false);
        return GpuTuningWriteResult.Ok();
    }

    public async Task<GpuTuningWriteResult> RevertAsync(CancellationToken cancellationToken = default)
    {
        GpuTuningPendingState? pending = _safetyStore.ReadPending();
        if (pending is null)
        {
            return GpuTuningWriteResult.Ok();
        }

        GpuTuningWriteResult? blocked = await RejectIfNotWritableAsync(pending.DeviceId, cancellationToken).ConfigureAwait(false);
        if (blocked is not null)
        {
            return blocked;
        }

        IGpuTuningProvider provider = Resolve(pending.DeviceId);
        GpuTuningWriteResult result = pending.Previous is not null
            ? await provider.ApplyAsync(pending.Previous, cancellationToken).ConfigureAwait(false)
            : await provider.ResetToStockAsync(pending.DeviceId, cancellationToken).ConfigureAwait(false);
        if (result.Success) _safetyStore.ClearPending();
        return result;
    }

    public async Task<GpuTuningWriteResult> ResetToStockAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        GpuTuningWriteResult? blocked = await RejectIfNotWritableAsync(deviceId, cancellationToken).ConfigureAwait(false);
        if (blocked is not null)
        {
            return blocked;
        }

        GpuTuningSavedProfile? stock = _safetyStore.ReadStock(deviceId);
        if (stock is not null)
        {
            return await ApplyWithSafetyAsync(ToApplyRequest(stock), cancellationToken).ConfigureAwait(false);
        }

        return await Resolve(deviceId).ResetToStockAsync(deviceId, cancellationToken).ConfigureAwait(false);
    }

    public void SaveProfile(GpuTuningSavedProfile profile) => _safetyStore.SaveProfile(profile);

    public GpuTuningSavedProfile? ReadProfile() => _safetyStore.ReadProfile();

    public GpuTuningSavedProfile? ReadStock(string deviceId) => _safetyStore.ReadStock(deviceId);

    public async Task RestorePendingOnLaunchAsync()
    {
        GpuTuningPendingState? pending = _safetyStore.ReadPending();
        if (pending is null)
        {
            GpuTuningSavedProfile? profile = _safetyStore.ReadProfile();
            if (profile is { ApplyAtStartup: true, Kept: true })
            {
                await DiscoverAsync().ConfigureAwait(false);
                GpuTuningWriteResult? blocked = await RejectIfNotWritableAsync(profile.DeviceId).ConfigureAwait(false);
                if (blocked is not null)
                {
                    App.logger.Warn("[GPU Tuner] Startup profile was skipped because the saved GPU cannot be tuned.");
                    return;
                }

                var restored = await Resolve(profile.DeviceId).ApplyAsync(ToApplyRequest(profile)).ConfigureAwait(false);
                if (!restored.Success) App.logger.Warn($"[GPU Tuner] Startup profile failed: {restored.Message}");
            }

            return;
        }

        await DiscoverAsync().ConfigureAwait(false);
        try
        {
            var blocked = await RejectIfNotWritableAsync(pending.DeviceId).ConfigureAwait(false);
            if (blocked is not null) return;

            var provider = Resolve(pending.DeviceId);
            var stock = _safetyStore.ReadStock(pending.DeviceId);
            var restored = stock is not null
                ? await provider.ApplyAsync(ToApplyRequest(stock)).ConfigureAwait(false)
                : await provider.ResetToStockAsync(pending.DeviceId).ConfigureAwait(false);
            if (restored.Success) _safetyStore.ClearPending();
            else App.logger.Warn($"[GPU Tuner] Pending restore failed: {restored.Message}");
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, "[GPU Tuner] Pending GPU settings could not be restored.");
        }
    }

    public void Dispose()
    {
        _adl.Dispose();
        _amd.Dispose();
    }

    private IGpuTuningProvider Resolve(string deviceId)
    {
        if (_providersByDevice.TryGetValue(deviceId, out IGpuTuningProvider? provider))
        {
            return provider;
        }

        if (_mock is not null)
        {
            return _mock;
        }

        if (deviceId.StartsWith("adl:", StringComparison.OrdinalIgnoreCase)) return _adl;

        if (deviceId.StartsWith("nvidia:", StringComparison.OrdinalIgnoreCase))
        {
            return _nvidia;
        }

        if (deviceId.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase) ||
            deviceId.StartsWith("amd:", StringComparison.OrdinalIgnoreCase))
        {
            return _amd;
        }

        return _monitoring;
    }

    private async Task<GpuTuningWriteResult?> RejectIfNotWritableAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        GpuTuningSnapshot snapshot = await ReadAsync(deviceId, cancellationToken).ConfigureAwait(false);
        if (GpuTuningCapabilityPolicy.CanWrite(snapshot.Device))
        {
            return null;
        }

        string reason = string.IsNullOrWhiteSpace(snapshot.Device.SupportReason)
            ? GpuTuningCapabilityPolicy.NotConfirmedDiscreteLockReason
            : snapshot.Device.SupportReason;
        return GpuTuningWriteResult.Fail(reason);
    }

    private async Task CaptureStockBaselinesAsync(IReadOnlyList<GpuTuningDevice> devices, CancellationToken cancellationToken)
    {
        foreach (GpuTuningDevice device in devices.Where(GpuTuningCapabilityPolicy.CanWrite))
        {
            var existing = _safetyStore.ReadStock(device.Id);
            if (existing is not null && (device.ProviderKey is not ("amd" or "nvidia") || existing.TuningSchemaVersion >= 1))
            {
                continue;
            }

            try
            {
                GpuTuningSnapshot snapshot = await ReadAsync(device.Id, cancellationToken).ConfigureAwait(false);
                if (!GpuTuningCapabilityPolicy.CanWrite(snapshot.Device))
                {
                    continue;
                }

                var baseline = FromSnapshot(snapshot);
                if (existing is not null && device.ProviderKey == "amd")
                {
                    // Older ADLX builds saved the minimum of the range as the fan reading.
                    baseline.CoreClock = existing.CoreClock ?? baseline.CoreClock;
                    baseline.MemoryClock = existing.MemoryClock ?? baseline.MemoryClock;
                    baseline.PowerLimit = existing.PowerLimit ?? baseline.PowerLimit;
                }
                _safetyStore.SaveStock(baseline);
            }
            catch (Exception exception)
            {
                App.logger.Warn(exception, "[GPU Tuner] Stock GPU settings could not be captured.");
            }
        }
    }

    private static GpuTuningSavedProfile FromSnapshot(GpuTuningSnapshot snapshot) => new()
    {
        DeviceId = snapshot.Device.Id,
        DeviceName = snapshot.Device.DisplayName,
        TuningSchemaVersion = 1,
        CoreClock = snapshot.CoreClock.IsSupported ? snapshot.CoreClock.Value : null,
        MemoryClock = snapshot.MemoryClock.IsSupported ? snapshot.MemoryClock.Value : null,
        PowerLimit = snapshot.PowerLimit.IsSupported ? snapshot.PowerLimit.Value : null,
        TemperatureTarget = snapshot.TemperatureTarget.IsSupported ? snapshot.TemperatureTarget.Value : null,
        FanSpeed = snapshot.FanSpeed.IsSupported ? snapshot.FanSpeed.Value : null,
        FanMode = snapshot.CurrentFanMode,
        Kept = false,
    };

    private GpuTuningApplyRequest ToApplyRequest(GpuTuningSavedProfile profile)
    {
        var provider = Resolve(profile.DeviceId);
        // Legacy NVIDIA profiles contain boost-curve points and sometimes raw PCM.
        // Legacy AMD profiles stored a placeholder instead of a measured fan speed.
        bool legacyNvidia = profile.TuningSchemaVersion < 1 && provider == _nvidia;
        bool skipFan = profile.TuningSchemaVersion < 1 && (provider == _amd || provider == _nvidia);
        return new GpuTuningApplyRequest
        {
            DeviceId = profile.DeviceId,
            Preset = GpuTunerPreset.Custom,
            CoreClock = legacyNvidia ? null : profile.CoreClock,
            MemoryClock = legacyNvidia ? null : profile.MemoryClock,
            PowerLimit = legacyNvidia && profile.PowerLimit > 1000 ? profile.PowerLimit / 1000 : profile.PowerLimit,
            TemperatureTarget = profile.TemperatureTarget,
            FanSpeed = skipFan ? null : profile.FanSpeed,
            FanMode = skipFan ? GpuFanMode.Automatic : profile.FanMode,
        };
    }
}
