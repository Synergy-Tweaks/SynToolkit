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
        Task.Run(() => DiscoverCore(), cancellationToken);

    public Task<GpuTuningSnapshot> ReadAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Task.Run(() => ReadCore(deviceId), cancellationToken);

    public Task<GpuTuningWriteResult> ApplyAsync(GpuTuningApplyRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(() => ApplyCore(request), cancellationToken);

    public Task<GpuTuningWriteResult> ResetToStockAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Task.Run(() => ResetCore(deviceId), cancellationToken);

    public Task<GpuTuningApplyRequest?> CaptureCurrentAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Task.Run(() => CaptureCore(deviceId), cancellationToken);

    private IReadOnlyList<GpuTuningDevice> DiscoverCore()
    {
        if (!TryInitialize())
        {
            return [];
        }

        try
        {
            return PhysicalGPU.GetPhysicalGPUs()
                .Select(gpu => ReadGpu(gpu).Device)
                .ToList();
        }
        catch (Exception exception)
        {
            _initError = exception.Message;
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

        if (request.Preset == GpuTunerPreset.Stock)
        {
            return ResetGpu(gpu);
        }

        GpuTuningSnapshot snapshot = ReadGpu(gpu);
        List<string> failures = [];

        if (request.Preset is GpuTunerPreset.Quiet or GpuTunerPreset.Performance)
        {
            ApplyRangePreset(gpu, snapshot, request.Preset, failures);
        }
        else
        {
            if (request.CoreClock is double core)
            {
                WriteClockOffset(gpu, PublicClockDomain.Graphics, core, failures);
            }

            if (request.MemoryClock is double memory)
            {
                WriteClockOffset(gpu, PublicClockDomain.Memory, memory, failures);
            }

            if (request.PowerLimit is double power)
            {
                WritePowerLimit(gpu, power, failures);
            }

            if (request.TemperatureTarget is double temp)
            {
                WriteTempTarget(gpu, temp, failures);
            }
        }

        WriteFan(gpu, request, failures);

        return failures.Count == 0
            ? GpuTuningWriteResult.Ok()
            : GpuTuningWriteResult.Fail(string.Join(" ", failures), failures);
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
                _initError = exception.Message;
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
            _initError = exception.Message;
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

        bool quiet = core.IsSupported || power.IsSupported || fan.IsSupported;
        bool performance = quiet;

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
            QuietPresetSupported = quiet,
            PerformancePresetSupported = performance,
            QuietPresetLockReason = quiet ? string.Empty : "The driver did not report usable ranges or defaults for a Quiet preset.",
            PerformancePresetLockReason = performance ? string.Empty : "The driver did not report usable ranges or defaults for a Performance preset.",
            FanAutomaticSupported = fanAuto,
            FanManualSupported = fanManual,
            FanCurveSupported = fanCurve,
            FanCurveLockReason = fanCurve ? string.Empty : curveReason,
            CurrentFanMode = fanMode,
            ApiStatusMessage = _initError ?? string.Empty,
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
            int level = gpu.ThermalInformation.CurrentThermalLevel;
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
            PrivateClockBoostRangesV1 ranges = GPUApi.GetClockBoostRanges(gpu.Handle);
            PrivateClockBoostTableV1 table = GPUApi.GetClockBoostTable(gpu.Handle);
            int index = ClockIndex(domain);
            if (ranges.ClockBoostRanges is null ||
                table.GPUDeltas is null ||
                index >= ranges.ClockBoostRanges.Length ||
                index >= table.GPUDeltas.Length)
            {
                return GpuTuningControl.Locked(missingReason);
            }

            PrivateClockBoostRangesV1.ClockBoostRange range = ranges.ClockBoostRanges[index];
            if (range.MaximumInkHz <= range.MinimumInkHz)
            {
                return GpuTuningControl.Locked(missingReason);
            }

            double minMhz = range.MinimumInkHz / 1000d;
            double maxMhz = range.MaximumInkHz / 1000d;
            double currentMhz = table.GPUDeltas[index].FrequencyDeltaInkHz / 1000d;
            return new GpuTuningControl
            {
                IsSupported = true,
                Min = minMhz,
                Max = maxMhz,
                Step = 1,
                Value = currentMhz,
                DefaultValue = 0,
                Unit = "MHz",
            };
        }
        catch (Exception exception)
        {
            return GpuTuningControl.Locked(exception.Message);
        }
    }

    private static GpuTuningControl ReadPowerLimit(PhysicalGPU gpu)
    {
        try
        {
            GPUPowerLimitInfo? info = gpu.PerformanceControl.PowerLimitInformation.FirstOrDefault();
            GPUPowerLimitPolicy? policy = gpu.PerformanceControl.PowerLimitPolicies.FirstOrDefault();
            if (info is not null && info.MaximumPowerInPercent > info.MinimumPowerInPercent)
            {
                return new GpuTuningControl
                {
                    IsSupported = true,
                    Min = info.MinimumPowerInPercent,
                    Max = info.MaximumPowerInPercent,
                    Step = 1,
                    Value = policy?.PowerTargetInPercent ?? info.DefaultPowerInPercent,
                    DefaultValue = info.DefaultPowerInPercent,
                    Unit = "%",
                };
            }

            PrivatePowerPoliciesInfoV1 nativeInfo = GPUApi.ClientPowerPoliciesGetInfo(gpu.Handle);
            PrivatePowerPoliciesStatusV1 status = GPUApi.ClientPowerPoliciesGetStatus(gpu.Handle);
            if (nativeInfo.PowerPolicyInfoEntries is null || nativeInfo.PowerPolicyInfoEntries.Length == 0)
            {
                return GpuTuningControl.Locked("The NVIDIA driver did not report a usable power-limit range.");
            }

            PrivatePowerPoliciesInfoV1.PowerPolicyInfoEntry entry = nativeInfo.PowerPolicyInfoEntries[0];
            if (entry.MaximumPowerInPCM <= entry.MinimumPowerInPCM)
            {
                return GpuTuningControl.Locked("The NVIDIA driver did not report a usable power-limit range.");
            }

            uint currentPcm = status.PowerPolicyStatusEntries is { Length: > 0 }
                ? status.PowerPolicyStatusEntries[0].PowerTargetInPCM
                : entry.DefaultPowerInPCM;

            return new GpuTuningControl
            {
                IsSupported = true,
                Min = entry.MinimumPowerInPCM,
                Max = entry.MaximumPowerInPCM,
                Step = 1,
                Value = currentPcm,
                DefaultValue = entry.DefaultPowerInPCM,
                Unit = "PCM",
            };
        }
        catch (Exception exception)
        {
            return GpuTuningControl.Locked(exception.Message);
        }
    }

    private static GpuTuningControl ReadTempTarget(PhysicalGPU gpu)
    {
        try
        {
            GPUThermalLimitInfo? info = gpu.PerformanceControl.ThermalLimitInformation.FirstOrDefault();
            if (info is not null && info.MaximumTemperature > info.MinimumTemperature)
            {
                int current = info.DefaultTemperature;
                try
                {
                    PrivateThermalPoliciesStatusV2 status = GPUApi.GetThermalPoliciesStatus(gpu.Handle);
                    if (status.ThermalPoliciesStatusEntries is { Length: > 0 })
                    {
                        current = status.ThermalPoliciesStatusEntries[0].TargetTemperature;
                    }
                }
                catch
                {
                    // Keep default if status cannot be read.
                }

                return new GpuTuningControl
                {
                    IsSupported = true,
                    Min = info.MinimumTemperature,
                    Max = info.MaximumTemperature,
                    Step = 1,
                    Value = current,
                    DefaultValue = info.DefaultTemperature,
                    Unit = "°C",
                };
            }

            PrivateThermalPoliciesInfoV2 nativeInfo = GPUApi.GetThermalPoliciesInfo(gpu.Handle);
            if (nativeInfo.ThermalPoliciesInfoEntries is null || nativeInfo.ThermalPoliciesInfoEntries.Length == 0)
            {
                return GpuTuningControl.Locked("The NVIDIA driver did not report a usable temperature-target range.");
            }

            PrivateThermalPoliciesInfoV2.ThermalPoliciesInfoEntry nativeEntry = nativeInfo.ThermalPoliciesInfoEntries[0];
            if (nativeEntry.MaximumTemperature <= nativeEntry.MinimumTemperature)
            {
                return GpuTuningControl.Locked("The NVIDIA driver did not report a usable temperature-target range.");
            }

            int nativeCurrent = nativeEntry.DefaultTemperature;
            try
            {
                PrivateThermalPoliciesStatusV2 status = GPUApi.GetThermalPoliciesStatus(gpu.Handle);
                if (status.ThermalPoliciesStatusEntries is { Length: > 0 })
                {
                    nativeCurrent = status.ThermalPoliciesStatusEntries[0].TargetTemperature;
                }
            }
            catch
            {
                // Keep default.
            }

            return new GpuTuningControl
            {
                IsSupported = true,
                Min = nativeEntry.MinimumTemperature,
                Max = nativeEntry.MaximumTemperature,
                Step = 1,
                Value = nativeCurrent,
                DefaultValue = nativeEntry.DefaultTemperature,
                Unit = "°C",
            };
        }
        catch (Exception exception)
        {
            return GpuTuningControl.Locked(exception.Message);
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
        curveReason = "NvAPIWrapper cooler policy tables are unavailable on this GPU.";
        mode = GpuFanMode.Automatic;

        try
        {
            GPUCooler? cooler = gpu.CoolerInformation.Coolers.FirstOrDefault();
            if (cooler is null)
            {
                return GpuTuningControl.Locked("The NVIDIA driver did not report a GPU cooler.");
            }

            automatic = true;
            int min = cooler.CurrentMinimumLevel > 0 ? cooler.CurrentMinimumLevel : cooler.DefaultMinimumLevel;
            int max = cooler.CurrentMaximumLevel > 0 ? cooler.CurrentMaximumLevel : cooler.DefaultMaximumLevel;
            if (max <= min)
            {
                min = 0;
                max = 100;
            }

            manual = cooler.ControlMode == CoolerControlMode.Variable || max > min;
            try
            {
                uint policyCount = 0;
                GPUApi.GetCoolerPolicyTable(gpu.Handle, CoolerPolicy.TemperatureContinuous, (uint)cooler.CoolerId, out policyCount);
                curve = true;
                curveReason = string.Empty;
            }
            catch (Exception exception)
            {
                curve = false;
                curveReason = exception.Message;
            }

            mode = cooler.CurrentPolicy == CoolerPolicy.Manual ? GpuFanMode.Manual : GpuFanMode.Automatic;
            return new GpuTuningControl
            {
                IsSupported = manual,
                LockReason = manual ? string.Empty : "Manual fan control is not supported on this cooler.",
                Min = min,
                Max = max,
                Step = 1,
                Value = cooler.CurrentLevel,
                DefaultValue = cooler.DefaultMaximumLevel,
                Unit = "%",
            };
        }
        catch (Exception exception)
        {
            return GpuTuningControl.Locked(exception.Message);
        }
    }

    private static void ApplyRangePreset(PhysicalGPU gpu, GpuTuningSnapshot snapshot, GpuTunerPreset preset, List<string> failures)
    {
        bool quiet = preset == GpuTunerPreset.Quiet;
        if (snapshot.CoreClock.IsSupported)
        {
            WriteClockOffset(gpu, PublicClockDomain.Graphics, quiet ? snapshot.CoreClock.Min : snapshot.CoreClock.Max, failures);
        }

        if (snapshot.MemoryClock.IsSupported)
        {
            WriteClockOffset(gpu, PublicClockDomain.Memory, quiet ? snapshot.MemoryClock.Min : snapshot.MemoryClock.DefaultValue, failures);
        }

        if (snapshot.PowerLimit.IsSupported)
        {
            WritePowerLimit(gpu, quiet ? snapshot.PowerLimit.Min : snapshot.PowerLimit.Max, failures);
        }

        if (snapshot.TemperatureTarget.IsSupported)
        {
            WriteTempTarget(gpu, quiet ? snapshot.TemperatureTarget.Min : snapshot.TemperatureTarget.Max, failures);
        }
    }

    private static void WriteClockOffset(PhysicalGPU gpu, PublicClockDomain domain, double mhz, List<string> failures)
    {
        try
        {
            PrivateClockBoostTableV1 table = GPUApi.GetClockBoostTable(gpu.Handle);
            PrivateClockBoostTableV1.GPUDelta[] deltas = table.GPUDeltas.ToArray();
            int index = ClockIndex(domain);
            if (index >= deltas.Length)
            {
                failures.Add("Clock boost table does not contain the requested domain.");
                return;
            }

            deltas[index] = new PrivateClockBoostTableV1.GPUDelta((int)Math.Round(mhz * 1000d));
            GPUApi.SetClockBoostTable(gpu.Handle, new PrivateClockBoostTableV1(deltas));
        }
        catch (Exception exception)
        {
            failures.Add(exception.Message);
        }
    }

    private static void WritePowerLimit(PhysicalGPU gpu, double value, List<string> failures)
    {
        try
        {
            PrivatePowerPoliciesInfoV1 info = GPUApi.ClientPowerPoliciesGetInfo(gpu.Handle);
            PrivatePowerPoliciesStatusV1 status = GPUApi.ClientPowerPoliciesGetStatus(gpu.Handle);
            if (info.PowerPolicyInfoEntries is null || info.PowerPolicyInfoEntries.Length == 0)
            {
                failures.Add("Power policy info is unavailable.");
                return;
            }

            PrivatePowerPoliciesInfoV1.PowerPolicyInfoEntry infoEntry = info.PowerPolicyInfoEntries[0];

            uint pcm;
            GPUPowerLimitInfo? managed = gpu.PerformanceControl.PowerLimitInformation.FirstOrDefault();
            if (managed is not null && managed.MaximumPowerInPercent > managed.MinimumPowerInPercent && value <= managed.MaximumPowerInPercent + 0.1)
            {
                double spanPercent = managed.MaximumPowerInPercent - managed.MinimumPowerInPercent;
                double spanPcm = infoEntry.MaximumPowerInPCM - infoEntry.MinimumPowerInPCM;
                double ratio = spanPercent <= 0 ? 0 : (value - managed.MinimumPowerInPercent) / spanPercent;
                pcm = (uint)Math.Round(infoEntry.MinimumPowerInPCM + (ratio * spanPcm));
            }
            else
            {
                pcm = (uint)Math.Round(value);
            }

            PrivatePowerPoliciesStatusV1.PowerPolicyStatusEntry[] entries = status.PowerPolicyStatusEntries
                .Select(_ => new PrivatePowerPoliciesStatusV1.PowerPolicyStatusEntry(pcm))
                .ToArray();
            if (entries.Length == 0)
            {
                entries = [new PrivatePowerPoliciesStatusV1.PowerPolicyStatusEntry(pcm)];
            }

            GPUApi.ClientPowerPoliciesSetStatus(gpu.Handle, new PrivatePowerPoliciesStatusV1(entries));
        }
        catch (Exception exception)
        {
            failures.Add(exception.Message);
        }
    }

    private static void WriteTempTarget(PhysicalGPU gpu, double value, List<string> failures)
    {
        try
        {
            PrivateThermalPoliciesInfoV2 info = GPUApi.GetThermalPoliciesInfo(gpu.Handle);
            if (info.ThermalPoliciesInfoEntries is null || info.ThermalPoliciesInfoEntries.Length == 0)
            {
                failures.Add("Thermal policy info is unavailable.");
                return;
            }

            PrivateThermalPoliciesInfoV2.ThermalPoliciesInfoEntry entry = info.ThermalPoliciesInfoEntries[0];

            GPUApi.SetThermalPoliciesStatus(
                gpu.Handle,
                new PrivateThermalPoliciesStatusV2(
                [
                    new PrivateThermalPoliciesStatusV2.ThermalPoliciesStatusEntry(entry.Controller, (int)Math.Round(value)),
                ]));
        }
        catch (Exception exception)
        {
            failures.Add(exception.Message);
        }
    }

    private static void WriteFan(PhysicalGPU gpu, GpuTuningApplyRequest request, List<string> failures)
    {
        try
        {
            if (request.FanMode == GpuFanMode.Automatic)
            {
                gpu.CoolerInformation.RestoreCoolerSettingsToDefault();
                return;
            }

            if (request.FanMode == GpuFanMode.CustomCurve)
            {
                GPUCooler? cooler = gpu.CoolerInformation.Coolers.FirstOrDefault();
                uint count = 0;
                PrivateCoolerPolicyTableV1 table = GPUApi.GetCoolerPolicyTable(
                    gpu.Handle,
                    CoolerPolicy.TemperatureContinuous,
                    (uint)(cooler?.CoolerId ?? 0),
                    out count);
                GPUApi.SetCoolerPolicyTable(gpu.Handle, (uint)(cooler?.CoolerId ?? 0), table, count);
                return;
            }

            if (request.FanSpeed is double fanSpeed)
            {
                gpu.CoolerInformation.SetCoolerSettings((int)Math.Round(fanSpeed), CoolerPolicy.Manual);
            }
        }
        catch (Exception exception)
        {
            failures.Add(exception.Message);
        }
    }

    private static GpuTuningWriteResult ResetGpu(PhysicalGPU gpu)
    {
        List<string> failures = [];
        try
        {
            PrivateClockBoostTableV1 table = GPUApi.GetClockBoostTable(gpu.Handle);
            PrivateClockBoostTableV1.GPUDelta[] deltas = table.GPUDeltas
                .Select(_ => new PrivateClockBoostTableV1.GPUDelta(0))
                .ToArray();
            GPUApi.SetClockBoostTable(gpu.Handle, new PrivateClockBoostTableV1(deltas));
        }
        catch (Exception exception)
        {
            failures.Add(exception.Message);
        }

        try
        {
            PrivatePowerPoliciesInfoV1 info = GPUApi.ClientPowerPoliciesGetInfo(gpu.Handle);
            if (info.PowerPolicyInfoEntries is { Length: > 0 })
            {
                PrivatePowerPoliciesInfoV1.PowerPolicyInfoEntry entry = info.PowerPolicyInfoEntries[0];
                GPUApi.ClientPowerPoliciesSetStatus(
                    gpu.Handle,
                    new PrivatePowerPoliciesStatusV1(
                    [
                        new PrivatePowerPoliciesStatusV1.PowerPolicyStatusEntry(entry.DefaultPowerInPCM),
                    ]));
            }
        }
        catch (Exception exception)
        {
            failures.Add(exception.Message);
        }

        try
        {
            PrivateThermalPoliciesInfoV2 info = GPUApi.GetThermalPoliciesInfo(gpu.Handle);
            if (info.ThermalPoliciesInfoEntries is { Length: > 0 })
            {
                PrivateThermalPoliciesInfoV2.ThermalPoliciesInfoEntry entry = info.ThermalPoliciesInfoEntries[0];
                GPUApi.SetThermalPoliciesStatus(
                    gpu.Handle,
                    new PrivateThermalPoliciesStatusV2(
                    [
                        new PrivateThermalPoliciesStatusV2.ThermalPoliciesStatusEntry(entry.Controller, entry.DefaultTemperature),
                    ]));
            }
        }
        catch (Exception exception)
        {
            failures.Add(exception.Message);
        }

        try
        {
            gpu.CoolerInformation.RestoreCoolerSettingsToDefault();
        }
        catch (Exception exception)
        {
            failures.Add(exception.Message);
        }

        return failures.Count == 0
            ? GpuTuningWriteResult.Ok()
            : GpuTuningWriteResult.Fail(string.Join(" ", failures), failures);
    }

    private static int ClockIndex(PublicClockDomain domain) => domain switch
    {
        PublicClockDomain.Graphics => 0,
        PublicClockDomain.Memory => 4,
        _ => (int)domain,
    };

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
