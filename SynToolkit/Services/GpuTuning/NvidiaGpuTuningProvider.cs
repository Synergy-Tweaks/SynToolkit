#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NvAPIWrapper;
using NvAPIWrapper.GPU;
using NvAPIWrapper.Native;
using NvAPIWrapper.Native.GPU;
using NvAPIWrapper.Native.GPU.Structures;
using SynToolkit.Models.GpuTuning;

namespace SynToolkit.Services.GpuTuning;

public sealed class NvidiaGpuTuningProvider : IGpuTuningProvider
{
    private static readonly object NvApiGate = new();
    private static bool _nvApiInitialized;
    private string? _initError;

    public string ProviderKey => "nvidia";

    public Task<IReadOnlyList<GpuTuningDevice>> DiscoverAsync(CancellationToken cancellationToken = default) =>
        RunLocked(() => DiscoverCore(), cancellationToken);

    public Task<GpuTuningSnapshot> ReadAsync(string deviceId, CancellationToken cancellationToken = default) =>
        RunLocked(() => ReadCore(deviceId), cancellationToken);

    public Task<GpuTuningWriteResult> ApplyAsync(GpuTuningApplyRequest request, CancellationToken cancellationToken = default) =>
        RunLocked(() => ApplyCore(request), cancellationToken);

    public Task<GpuTuningWriteResult> ResetToStockAsync(string deviceId, CancellationToken cancellationToken = default) =>
        RunLocked(() => ResetCore(deviceId), cancellationToken);

    public Task<GpuTuningApplyRequest?> CaptureCurrentAsync(string deviceId, CancellationToken cancellationToken = default) =>
        RunLocked(() => CaptureCore(deviceId), cancellationToken);

    internal string? InitializationError => _initError;

    private static Task<T> RunLocked<T>(Func<T> action, CancellationToken token) =>
        Task.Run(() =>
        {
            lock (NvApiGate)
            {
                token.ThrowIfCancellationRequested();
                return action();
            }
        }, token);

    private IReadOnlyList<GpuTuningDevice> DiscoverCore()
    {
        if (!TryInitialize())
        {
            return [];
        }

        try
        {
            _initError = null;
            var devices = new List<GpuTuningDevice>();
            foreach (var gpu in PhysicalGPU.GetPhysicalGPUs())
            {
                try { devices.Add(ReadGpu(gpu).Device); }
                catch (Exception exception) { _initError = Describe(exception); }
            }
            return devices;
        }
        catch (Exception exception)
        {
            _initError = Describe(exception);
            return [];
        }
    }

    private GpuTuningSnapshot ReadCore(string deviceId)
    {
        PhysicalGPU? gpu = FindGpu(deviceId);
        return gpu is null
            ? MonitoringSnapshot(deviceId, _initError ?? "The NVIDIA GPU is no longer available through NvAPI.")
            : ReadGpu(gpu);
    }

    private GpuTuningWriteResult ApplyCore(GpuTuningApplyRequest request)
    {
        if (!GpuTuningAdmin.IsAdministrator())
        {
            return GpuTuningWriteResult.Fail(GpuTuningAdmin.AdminRequiredMessage);
        }

        PhysicalGPU? gpu = FindGpu(request.DeviceId);
        if (gpu is null)
        {
            return GpuTuningWriteResult.Fail(_initError ?? "The NVIDIA GPU is no longer available through NvAPI.");
        }

        if (TryGetWriteLockReason(gpu, out string lockReason))
        {
            return GpuTuningWriteResult.Fail(lockReason);
        }

        return ApplySettings(gpu, request);
    }

    private GpuTuningWriteResult ResetCore(string deviceId)
    {
        if (!GpuTuningAdmin.IsAdministrator())
        {
            return GpuTuningWriteResult.Fail(GpuTuningAdmin.AdminRequiredMessage);
        }

        PhysicalGPU? gpu = FindGpu(deviceId);
        if (gpu is null)
        {
            return GpuTuningWriteResult.Fail("The NVIDIA GPU is no longer available through NvAPI.");
        }

        return TryGetWriteLockReason(gpu, out string lockReason)
            ? GpuTuningWriteResult.Fail(lockReason)
            : ResetGpu(gpu);
    }

    private GpuTuningApplyRequest? CaptureCore(string deviceId)
    {
        GpuTuningSnapshot snapshot = ReadCore(deviceId);
        if (snapshot.Device.SupportLevel == GpuTuningSupportLevel.MonitoringOnly)
        {
            return null;
        }

        return new GpuTuningApplyRequest
        {
            DeviceId = deviceId,
            Preset = GpuTunerPreset.Custom,
            CoreClock = snapshot.CoreClock.IsSupported ? snapshot.CoreClock.Value : null,
            MemoryClock = snapshot.MemoryClock.IsSupported ? snapshot.MemoryClock.Value : null,
            PowerLimit = snapshot.PowerLimit.IsSupported ? snapshot.PowerLimit.Value : null,
            TemperatureTarget = snapshot.TemperatureTarget.IsSupported ? snapshot.TemperatureTarget.Value : null,
            FanSpeed = snapshot.FanSpeed.IsSupported ? snapshot.FanSpeed.Value : null,
            FanMode = snapshot.CurrentFanMode,
        };
    }

    // NVIDIAApiException.Message calls back into NVAPI, which can itself be unavailable.
    private static string Describe(Exception exception) =>
        exception is NvAPIWrapper.Native.Exceptions.NVIDIAApiException api
            ? $"NVAPI returned {api.Status}."
            : exception.Message;

    private bool TryInitialize()
    {
        lock (NvApiGate)
        {
            if (_nvApiInitialized)
            {
                return true;
            }

            try
            {
                NVIDIA.Initialize();
                _nvApiInitialized = true;
                _initError = null;
                return true;
            }
            catch (Exception exception)
            {
                _initError = Describe(exception);
                return false;
            }
        }
    }

    private PhysicalGPU? FindGpu(string deviceId)
    {
        if (!TryInitialize())
        {
            return null;
        }

        try
        {
            return PhysicalGPU.GetPhysicalGPUs()
                .FirstOrDefault(gpu => string.Equals(DeviceId(gpu), deviceId, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception exception)
        {
            _initError = Describe(exception);
            return null;
        }
    }

    private GpuTuningSnapshot ReadGpu(PhysicalGPU gpu)
    {
        GpuTuningLiveStats stats = ReadStats(gpu);
        GpuHardwareClass hardwareClass = ReadHardwareClass(gpu);
        if (TryGetWriteLockReason(gpu, out string discreteLock))
        {
            GpuTuningControl locked = GpuTuningControl.Locked(discreteLock);
            return new GpuTuningSnapshot
            {
                Device = new GpuTuningDevice
                {
                    Id = DeviceId(gpu),
                    DisplayName = SafeName(gpu),
                    Vendor = "NVIDIA",
                    HardwareClass = hardwareClass,
                    SupportLevel = GpuTuningSupportLevel.MonitoringOnly,
                    SupportReason = discreteLock,
                    ProviderKey = ProviderKey,
                },
                Stats = stats,
                CoreClock = locked,
                MemoryClock = locked,
                PowerLimit = locked,
                TemperatureTarget = locked,
                FanSpeed = locked,
                QuietPresetLockReason = discreteLock,
                PerformancePresetLockReason = discreteLock,
                FanCurveLockReason = discreteLock,
                ApiStatusMessage = discreteLock,
            };
        }

        GpuTuningControl core = ReadClockOffset(gpu, PublicClockDomain.Graphics, "The NVIDIA driver did not report a graphics clock-offset range.");
        GpuTuningControl memory = ReadClockOffset(gpu, PublicClockDomain.Memory, "The NVIDIA driver did not report a memory clock-offset range.");
        GpuTuningControl power = ReadPowerLimit(gpu);
        GpuTuningControl temp = ReadTempTarget(gpu);
        GpuTuningControl fan = ReadFan(gpu, out bool fanAuto, out bool fanManual, out bool fanCurve, out string curveReason, out GpuFanMode fanMode);

        int writable = new[] { core, memory, power, temp, fan }.Count(control => control.IsSupported);
        GpuTuningSupportLevel level = writable == 0
            ? GpuTuningSupportLevel.MonitoringOnly
            : writable < 3
                ? GpuTuningSupportLevel.PartialSupport
                : GpuTuningSupportLevel.TuningSupported;


        return new GpuTuningSnapshot
        {
            Device = new GpuTuningDevice
            {
                Id = DeviceId(gpu),
                DisplayName = SafeName(gpu),
                Vendor = "NVIDIA",
                HardwareClass = hardwareClass,
                SupportLevel = level,
                SupportReason = level == GpuTuningSupportLevel.MonitoringOnly
                    ? "NvAPI reported no writable tuning controls for this GPU."
                    : string.Empty,
                ProviderKey = ProviderKey,
            },
            Stats = stats,
            CoreClock = core,
            MemoryClock = memory,
            PowerLimit = power,
            TemperatureTarget = temp,
            FanSpeed = fan,
            QuietPresetLockReason = "NVAPI does not expose a Quiet preset.",
            PerformancePresetLockReason = "NVAPI does not expose a Performance preset.",
            FanAutomaticSupported = fanAuto,
            FanManualSupported = fanManual,
            FanCurveSupported = fanCurve,
            FanCurveLockReason = fanCurve ? string.Empty : curveReason,
            CurrentFanMode = fanMode,
            ApiStatusMessage = string.Empty,
        };
    }

    private static GpuTuningLiveStats ReadStats(PhysicalGPU gpu)
    {
        string core = "—";
        string memory = "—";
        string temp = "—";
        string power = "—";
        string fan = "—";

        try
        {
            var clocks = gpu.CurrentClockFrequencies;
            if (clocks.GraphicsClock.IsPresent)
            {
                core = FormatClockMhz(clocks.GraphicsClock.Frequency);
            }

            if (clocks.MemoryClock.IsPresent)
            {
                memory = FormatClockMhz(clocks.MemoryClock.Frequency);
            }
        }
        catch
        {
            // Leave unreadable clocks as —.
        }

        try
        {
            int level = gpu.ThermalInformation.ThermalSensors
                .FirstOrDefault(sensor => sensor.Target == ThermalSettingsTarget.GPU)?.CurrentTemperature ?? 0;
            if (level > 0)
            {
                temp = $"{level.ToString(CultureInfo.CurrentCulture)} °C";
            }
        }
        catch
        {
            // Leave unreadable temperature as —.
        }

        try
        {
            GPUPowerTopologyStatus? entry = gpu.PowerTopologyInformation.PowerTopologyEntries.FirstOrDefault();
            if (entry is not null)
            {
                if (entry.PowerUsageInPercent > 0)
                {
                    power = $"{entry.PowerUsageInPercent.ToString("0.#", CultureInfo.CurrentCulture)} %";
                }
                else if (entry.PowerUsageInPCM > 0)
                {
                    power = $"{entry.PowerUsageInPCM.ToString(CultureInfo.CurrentCulture)} PCM";
                }
            }
        }
        catch
        {
            // Power topology has no watt reading in this API; do not invent watts.
        }

        try
        {
            int rpm = gpu.CoolerInformation.CurrentFanSpeedInRPM;
            int fanLevel = gpu.CoolerInformation.CurrentFanSpeedLevel;
            if (rpm > 0)
            {
                fan = $"{rpm.ToString(CultureInfo.CurrentCulture)} RPM";
            }
            else if (fanLevel > 0)
            {
                fan = $"{fanLevel.ToString(CultureInfo.CurrentCulture)} %";
            }
        }
        catch
        {
            // Leave unreadable fan as —.
        }

        return new GpuTuningLiveStats
        {
            CoreClock = core,
            MemoryClock = memory,
            Temperature = temp,
            Power = power,
            Fan = fan,
        };
    }

    private static GpuTuningControl ReadClockOffset(PhysicalGPU gpu, PublicClockDomain domain, string missingReason)
    {
        try
        {
            var states = GPUApi.GetPerformanceStates20(gpu.Handle);
            if (!states.Clocks.TryGetValue(PerformanceStateId.P0_3DPerformance, out var clocks))
                return GpuTuningControl.Locked(missingReason);

            var clock = clocks.FirstOrDefault(entry => entry.DomainId == domain);
            if (clock is null || !clock.IsEditable) return GpuTuningControl.Locked(missingReason);
            var delta = clock.FrequencyDeltaInkHz;
            return Limit(delta.DeltaRange.Minimum / 1000d, delta.DeltaRange.Maximum / 1000d,
                delta.DeltaValue / 1000d, 0, "MHz");
        }
        catch (Exception exception)
        {
            return GpuTuningControl.Locked(Describe(exception));
        }
    }

    internal static GpuTuningControl Limit(double min, double max, double current, double stock, string unit)
    {
        if (max <= min || current < min || current > max)
            return GpuTuningControl.Locked("NVAPI returned an unusable range or current value.");
        return new GpuTuningControl
        {
            IsSupported = true, Min = min, Max = max, Step = 1,
            Value = current, DefaultValue = stock, Unit = unit,
        };
    }

    private static GpuTuningControl ReadPowerLimit(PhysicalGPU gpu)
    {
        try
        {
            var info = GPUApi.ClientPowerPoliciesGetInfo(gpu.Handle).PowerPolicyInfoEntries
                .First(entry => entry.PerformanceStateId == PerformanceStateId.P0_3DPerformance);
            var status = GPUApi.ClientPowerPoliciesGetStatus(gpu.Handle).PowerPolicyStatusEntries
                .First(entry => entry.PerformanceStateId == info.PerformanceStateId);
            return Limit(info.MinimumPowerInPCM / 1000d, info.MaximumPowerInPCM / 1000d,
                status.PowerTargetInPCM / 1000d, info.DefaultPowerInPCM / 1000d, "%");
        }
        catch (Exception exception)
        {
            return GpuTuningControl.Locked($"NVAPI power policy unavailable: {Describe(exception)}");
        }
    }

    private static GpuTuningControl ReadTempTarget(PhysicalGPU gpu)
    {
        try
        {
            var info = GPUApi.GetThermalPoliciesInfo(gpu.Handle).ThermalPoliciesInfoEntries.First();
            var status = GPUApi.GetThermalPoliciesStatus(gpu.Handle).ThermalPoliciesStatusEntries
                .First(entry => entry.Controller == info.Controller);
            return Limit(info.MinimumTemperature, info.MaximumTemperature,
                status.TargetTemperature, info.DefaultTemperature, "�C");
        }
        catch (Exception exception)
        {
            return GpuTuningControl.Locked($"NVAPI thermal policy unavailable: {Describe(exception)}");
        }
    }

    private static GpuTuningControl ReadFan(
        PhysicalGPU gpu,
        out bool automatic,
        out bool manual,
        out bool curve,
        out string curveReason,
        out GpuFanMode mode)
    {
        automatic = false;
        manual = false;
        curve = false;
        curveReason = "NVIDIA fan control supports automatic and manual modes.";
        mode = GpuFanMode.Automatic;

        try
        {
            var coolers = gpu.CoolerInformation.Coolers.ToArray();
            if (coolers.Length == 0 || coolers.Any(c => c.ControlMode != CoolerControlMode.Variable))
                return GpuTuningControl.Locked("No adjustable NVIDIA fan group was reported.");

            bool isManual = coolers[0].CurrentPolicy == CoolerPolicy.Manual;
            int level = coolers[0].CurrentLevel;
            if (isManual && TryReadFanControl(gpu, out var control))
            {
                var entries = control.FanCoolersControlEntries;
                if (entries.Length != coolers.Length || entries.Any(e => e.ControlMode != FanCoolersControlMode.Manual ||
                    e.Level != entries[0].Level))
                    return GpuTuningControl.Locked("Independent fan settings cannot be restored by a single slider.");
                level = checked((int)entries[0].Level);
            }
            else if (coolers.Any(c => (c.CurrentPolicy == CoolerPolicy.Manual) != isManual ||
                (isManual && c.CurrentLevel != coolers[0].CurrentLevel)))
                return GpuTuningControl.Locked("Independent fan settings cannot be restored by a single slider.");

            int min = coolers.Max(c => c.CurrentMinimumLevel);
            int max = coolers.Min(c => c.CurrentMaximumLevel);
            if (min < 0 || max > 100 || max <= min ||
                (isManual && (level < min || level > max)))
                return GpuTuningControl.Locked("No common fan speed range was reported.");

            automatic = manual = true;
            mode = isManual ? GpuFanMode.Manual : GpuFanMode.Automatic;
            return Limit(min, max, Math.Clamp(level, min, max), max, "%");
        }
        catch (Exception exception)
        {
            return GpuTuningControl.Locked(Describe(exception));
        }
    }

    private GpuTuningWriteResult ResetGpu(PhysicalGPU gpu) =>
        ApplySettings(gpu, new() { Preset = GpuTunerPreset.Stock });

    private GpuTuningWriteResult ApplySettings(PhysicalGPU gpu, GpuTuningApplyRequest request)
    {
        if (request.Preset is GpuTunerPreset.Quiet or GpuTunerPreset.Performance)
            return GpuTuningWriteResult.Fail("NVAPI does not expose this preset.");

        var before = ReadGpu(gpu);
        if (!before.Device.CanWrite) return GpuTuningWriteResult.Fail(before.Device.SupportReason);
        bool reset = request.Preset == GpuTunerPreset.Stock;
        var errors = new List<string>();
        double? Change(string label, GpuTuningControl control, double? requested)
        {
            if (reset) requested = control.IsSupported ? control.DefaultValue : null;
            if (requested is not double value) return null;
            if (!Accepts(control, value))
            {
                errors.Add($"{label} is unavailable or outside the NVAPI range.");
                return null;
            }
            return value == control.Value ? null : value;
        }

        double? core = Change("Core", before.CoreClock, request.CoreClock);
        double? memory = Change("Memory", before.MemoryClock, request.MemoryClock);
        double? power = Change("Power", before.PowerLimit, request.PowerLimit);
        double? temp = Change("Temperature", before.TemperatureTarget, request.TemperatureTarget);
        var mode = reset ? GpuFanMode.Automatic : request.FanMode;
        bool changeFan = (reset || request.FanSpeed.HasValue || mode != GpuFanMode.Automatic) &&
            (mode != before.CurrentFanMode || mode == GpuFanMode.Manual && request.FanSpeed != before.FanSpeed.Value);
        if (changeFan && !(mode == GpuFanMode.Automatic && before.FanAutomaticSupported ||
            mode == GpuFanMode.Manual && before.FanManualSupported && request.FanSpeed is double speed &&
            Accepts(before.FanSpeed, speed) && speed == Math.Round(speed)))
            errors.Add("NVAPI fan mode or speed is unavailable.");
        if (errors.Count > 0) return GpuTuningWriteResult.Fail(string.Join(" ", errors), errors);

        try
        {
            if (core.HasValue || memory.HasValue)
                GPUApi.SetPerformanceStates20(gpu.Handle, ClockChanges(core, memory));
            if (power is double percent)
            {
                var entries = GPUApi.ClientPowerPoliciesGetStatus(gpu.Handle).PowerPolicyStatusEntries;
                SetPowerTarget(entries, percent);
                GPUApi.ClientPowerPoliciesSetStatus(gpu.Handle, new PrivatePowerPoliciesStatusV1(entries));
            }
            if (temp is double target)
            {
                var controller = GPUApi.GetThermalPoliciesInfo(gpu.Handle).ThermalPoliciesInfoEntries.First().Controller;
                var entries = GPUApi.GetThermalPoliciesStatus(gpu.Handle).ThermalPoliciesStatusEntries;
                int index = Array.FindIndex(entries, entry => entry.Controller == controller);
                entries[index] = new(entries[index].PerformanceStateId, controller, checked((int)target));
                GPUApi.SetThermalPoliciesStatus(gpu.Handle, new PrivateThermalPoliciesStatusV2(entries));
            }
            if (changeFan)
            {
                WriteFan(gpu, mode, (int)(request.FanSpeed ?? 0), before);
            }
        }
        catch (Exception exception)
        {
            return GpuTuningWriteResult.Fail($"NVAPI write failed: {Describe(exception)}");
        }

        for (int retry = 0; retry < 4; retry++)
        {
            if (retry > 0) Thread.Sleep(150);
            var actual = ReadGpu(gpu);
            errors.Clear();
            void Verify(string name, double? expected, GpuTuningControl control)
            {
                if (expected is double value && (!control.IsSupported || Math.Abs(control.Value - value) > 0.001))
                    errors.Add($"NVAPI {name}: requested {value}, read back {(control.IsSupported ? control.Value.ToString() : control.LockReason)}.");
            }
            Verify("core", core, actual.CoreClock);
            Verify("memory", memory, actual.MemoryClock);
            Verify("power", power, actual.PowerLimit);
            Verify("temperature", temp, actual.TemperatureTarget);
            if (changeFan)
            {
                if (!actual.FanSpeed.IsSupported || actual.CurrentFanMode != mode) errors.Add("Fan mode did not change.");
                if (mode == GpuFanMode.Manual) Verify("fan", request.FanSpeed, actual.FanSpeed);
            }
            if (errors.Count == 0) return GpuTuningWriteResult.Ok();
        }
        return GpuTuningWriteResult.Fail(string.Join(" ", errors), errors);
    }

    private static bool TryReadFanControl(PhysicalGPU gpu, out PrivateFanCoolersControlV1 control)
    {
        try
        {
            control = GPUApi.GetClientFanCoolersControl(gpu.Handle);
            return control.FanCoolersControlEntries.Length > 0;
        }
        catch
        {
            control = default;
            return false;
        }
    }

    internal static PrivateFanCoolersControlV1 FanChanges(PrivateFanCoolersControlV1 current, GpuFanMode mode, int level) =>
        new(current.FanCoolersControlEntries.Select(entry =>
            mode == GpuFanMode.Manual
                ? new PrivateFanCoolersControlV1.FanCoolersControlEntry(entry.CoolerId, FanCoolersControlMode.Manual, checked((uint)level))
                : new PrivateFanCoolersControlV1.FanCoolersControlEntry(entry.CoolerId, FanCoolersControlMode.Auto))
            .ToArray(), current.UnknownUInt);

    private static void WriteFan(PhysicalGPU gpu, GpuFanMode mode, int level, GpuTuningSnapshot before)
    {
        var fans = gpu.CoolerInformation;
        var ids = fans.Coolers.Select(c => c.CoolerId).OrderBy(id => id).ToArray();
        if (TryReadFanControl(gpu, out var current) &&
            current.FanCoolersControlEntries.Select(c => (int)c.CoolerId).OrderBy(id => id).SequenceEqual(ids))
        {
            GPUApi.SetClientFanCoolersControl(gpu.Handle, FanChanges(current, mode, level));
            return;
        }

        // The legacy API addresses one cooler at a time. Undo a partial group write.
        void SetGroup(GpuFanMode fanMode, int speed)
        {
            if (fanMode == GpuFanMode.Automatic) fans.RestoreCoolerSettingsToDefault(ids);
            else foreach (int id in ids) fans.SetCoolerSettings(id, CoolerPolicy.Manual, speed);
        }
        try
        {
            SetGroup(mode, level);
        }
        catch
        {
            SetGroup(before.CurrentFanMode, (int)before.FanSpeed.Value);
            throw;
        }
    }

    internal static bool Accepts(GpuTuningControl control, double value) =>
        control.IsSupported && double.IsFinite(value) && value >= control.Min && value <= control.Max;

    internal static void SetPowerTarget(PrivatePowerPoliciesStatusV1.PowerPolicyStatusEntry[] entries, double percent)
    {
        int index = Array.FindIndex(entries, entry => entry.PerformanceStateId == PerformanceStateId.P0_3DPerformance);
        if (index < 0) throw new InvalidOperationException("NVAPI P0 power policy is unavailable.");
        entries[index] = new(checked((uint)Math.Round(percent * 1000)));
    }

    // Boost table positions are voltage/frequency points. P0 deltas are keyed by clock domain.
    internal static PerformanceStates20InfoV3 ClockChanges(double? core, double? memory)
    {
        var clocks = new List<PerformanceStates20ClockEntryV1>();
        void Add(PublicClockDomain domain, double? mhz)
        {
            if (mhz is double value)
                clocks.Add(new(domain, new PerformanceStates20ParameterDelta(checked((int)Math.Round(value * 1000)))));
        }
        Add(PublicClockDomain.Graphics, core);
        Add(PublicClockDomain.Memory, memory);
        var state = new PerformanceStates20InfoV1.PerformanceState20(PerformanceStateId.P0_3DPerformance, clocks.ToArray(), []);
        return new([state], (uint)clocks.Count, 0);
    }

    private static string FormatClockMhz(uint frequency)
    {
        double mhz = frequency >= 10000 ? frequency / 1000d : frequency;
        return $"{mhz.ToString("0", CultureInfo.CurrentCulture)} MHz";
    }

    private static string DeviceId(PhysicalGPU gpu) => $"nvidia:{gpu.GPUId}";

    private static string SafeName(PhysicalGPU gpu)
    {
        try
        {
            return gpu.FullName;
        }
        catch
        {
            return "NVIDIA GPU";
        }
    }

    private GpuTuningSnapshot MonitoringSnapshot(string deviceId, string reason) => new()
    {
        Device = new GpuTuningDevice
        {
            Id = deviceId,
            DisplayName = deviceId,
            Vendor = "NVIDIA",
            HardwareClass = GpuHardwareClass.Unknown,
            SupportLevel = GpuTuningSupportLevel.MonitoringOnly,
            SupportReason = reason,
            ProviderKey = ProviderKey,
        },
        ApiStatusMessage = reason,
    };

    private static GpuHardwareClass ReadHardwareClass(PhysicalGPU gpu)
    {
        try
        {
            return gpu.GPUType switch
            {
                GPUType.Discrete => GpuHardwareClass.Discrete,
                GPUType.Integrated => GpuHardwareClass.Integrated,
                _ => GpuHardwareClass.Unknown,
            };
        }
        catch
        {
            return GpuHardwareClass.Unknown;
        }
    }

    private static bool TryGetWriteLockReason(PhysicalGPU gpu, out string reason)
    {
        GpuHardwareClass hardwareClass = ReadHardwareClass(gpu);
        if (hardwareClass == GpuHardwareClass.Discrete)
        {
            reason = string.Empty;
            return false;
        }

        reason = GpuTuningCapabilityPolicy.LockReasonFor(hardwareClass, "NVIDIA");
        return true;
    }
}
