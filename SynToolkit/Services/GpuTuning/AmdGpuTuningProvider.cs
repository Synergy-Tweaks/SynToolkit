#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SynToolkit.Models.GpuTuning;
using SynToolkit.Services.GpuTuning.Adlx;

namespace SynToolkit.Services.GpuTuning;

public sealed class AmdGpuTuningProvider : IGpuTuningProvider, IDisposable
{
    private readonly object _gate = new();
    private AdlxSession? _session;
    private string? _initError;

    public string ProviderKey => "amd";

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

    internal string? RuntimePath => _session?.RuntimePath;
    internal string? InitializationError => _initError;

    private Task<T> RunLocked<T>(Func<T> action, CancellationToken token) =>
        Task.Run(() =>
        {
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                return action();
            }
        }, token);

    public void Dispose()
    {
        lock (_gate)
        {
            _session?.Dispose();
            _session = null;
        }
    }

    private IReadOnlyList<GpuTuningDevice> DiscoverCore()
    {
        // Check again must retry a previous load/initialization failure.
        if (_initError is not null)
        {
            _session?.Dispose();
            _session = null;
        }
        if (!TryEnsureSession(out AdlxSession session))
        {
            return [];
        }

        List<GpuTuningDevice> devices = [];
        foreach (AdlxGpuHandle gpu in EnumerateGpus(session))
        {
            using (gpu)
            {
                GpuTuningSnapshot snapshot = ReadGpu(session, gpu);
                devices.Add(snapshot.Device);
            }
        }

        return devices;
    }

    private GpuTuningSnapshot ReadCore(string deviceId)
    {
        if (!TryEnsureSession(out AdlxSession session))
        {
            return MonitoringSnapshot(deviceId, _initError ?? "ADLX is unavailable.");
        }

        AdlxGpuHandle? match = FindGpu(session, deviceId);
        if (match is null)
        {
            return MonitoringSnapshot(deviceId, "The AMD GPU is no longer available through ADLX.");
        }

        using (match)
        {
            return ReadGpu(session, match);
        }
    }

    private GpuTuningWriteResult ApplyCore(GpuTuningApplyRequest request)
    {
        if (!GpuTuningAdmin.IsAdministrator())
        {
            return GpuTuningWriteResult.Fail(GpuTuningAdmin.AdminRequiredMessage);
        }

        if (!TryEnsureSession(out AdlxSession session))
        {
            return GpuTuningWriteResult.Fail(_initError ?? "ADLX is unavailable.");
        }

        AdlxGpuHandle? gpu = FindGpu(session, request.DeviceId);
        if (gpu is null)
        {
            return GpuTuningWriteResult.Fail("The AMD GPU is no longer available through ADLX.");
        }

        using (gpu)
        {
            if (!gpu.IsDiscrete)
            {
                return GpuTuningWriteResult.Fail(gpu.WriteLockReason);
            }

            if (request.Preset == GpuTunerPreset.Stock)
            {
                return ResetGpu(session, gpu);
            }

            List<string> failures = [];
            IntPtr tuning = IntPtr.Zero;
            try
            {
                if (!TryGetTuningServices(session, out tuning))
                {
                    return GpuTuningWriteResult.Fail("ADLX GPU tuning services are unavailable.");
                }

                if (request.Preset is GpuTunerPreset.Quiet or GpuTunerPreset.Performance)
                {
                    return ApplyPreset(tuning, gpu.Pointer, request.Preset);
                }

                ApplyManual(tuning, gpu.Pointer, request, failures);
            }
            finally
            {
                AdlxNative.Release(tuning);
            }

            return failures.Count == 0
                ? GpuTuningWriteResult.Ok()
                : GpuTuningWriteResult.Fail(string.Join(" ", failures), failures);
        }
    }

    private GpuTuningWriteResult ResetCore(string deviceId)
    {
        if (!GpuTuningAdmin.IsAdministrator())
        {
            return GpuTuningWriteResult.Fail(GpuTuningAdmin.AdminRequiredMessage);
        }

        if (!TryEnsureSession(out AdlxSession session))
        {
            return GpuTuningWriteResult.Fail(_initError ?? "ADLX is unavailable.");
        }

        AdlxGpuHandle? gpu = FindGpu(session, deviceId);
        if (gpu is null)
        {
            return GpuTuningWriteResult.Fail("The AMD GPU is no longer available through ADLX.");
        }

        using (gpu)
        {
            return gpu.IsDiscrete
                ? ResetGpu(session, gpu)
                : GpuTuningWriteResult.Fail(gpu.WriteLockReason);
        }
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
            FanSpeed = snapshot.FanSpeed.IsSupported ? snapshot.FanSpeed.Value : null,
            FanMode = snapshot.CurrentFanMode,
        };
    }

    private bool TryEnsureSession(out AdlxSession session)
    {
        lock (_gate)
        {
            _session ??= new AdlxSession();
            if (_session.TryInitialize())
            {
                session = _session;
                _initError = null;
                return true;
            }

            _initError = _session.InitError;
            session = _session;
            return false;
        }
    }

    private GpuTuningSnapshot ReadGpu(AdlxSession session, AdlxGpuHandle gpu)
    {
        GpuTuningLiveStats stats = ReadMetrics(session, gpu.Pointer);
        if (!gpu.IsDiscrete)
        {
            GpuTuningControl locked = GpuTuningControl.Locked(gpu.WriteLockReason);
            return new GpuTuningSnapshot
            {
                Device = new GpuTuningDevice
                {
                    Id = gpu.Id,
                    DisplayName = gpu.Name,
                    Vendor = "AMD",
                    HardwareClass = gpu.HardwareClass,
                    SupportLevel = GpuTuningSupportLevel.MonitoringOnly,
                    SupportReason = gpu.WriteLockReason,
                    ProviderKey = ProviderKey,
                },
                Stats = stats,
                CoreClock = locked,
                MemoryClock = locked,
                PowerLimit = locked,
                TemperatureTarget = locked,
                FanSpeed = locked,
                QuietPresetLockReason = gpu.WriteLockReason,
                PerformancePresetLockReason = gpu.WriteLockReason,
                FanCurveLockReason = gpu.WriteLockReason,
                ApiStatusMessage = gpu.WriteLockReason,
            };
        }

        IntPtr tuning = IntPtr.Zero;
        GpuTuningControl core = GpuTuningControl.Locked("Manual graphics tuning is not supported on this GPU.");
        GpuTuningControl memory = GpuTuningControl.Locked("Manual VRAM tuning is not supported on this GPU.");
        GpuTuningControl power = GpuTuningControl.Locked("Manual power tuning is not supported on this GPU.");
        GpuTuningControl fan = GpuTuningControl.Locked("Manual fan tuning is not supported on this GPU.");
        GpuTuningControl temp = GpuTuningControl.Locked("AMD ADLX does not expose a temperature-target write on this interface.");
        bool quiet = false;
        bool performance = false;
        string quietReason = "Quiet preset tuning is not supported on this GPU.";
        string performanceReason = "Performance preset tuning is not supported on this GPU.";
        bool fanAuto = false;
        bool fanManual = false;
        bool fanCurve = false;
        string fanCurveReason = "Custom fan curves are not supported on this GPU.";
        GpuFanMode fanMode = GpuFanMode.Automatic;

        try
        {
            if (TryGetTuningServices(session, out tuning))
            {
                core = ReadGfx(tuning, gpu.Pointer);
                memory = ReadVram(tuning, gpu.Pointer);
                power = ReadPower(tuning, gpu.Pointer);
                (fan, fanAuto, fanManual, fanCurve, fanCurveReason, fanMode) = ReadFan(tuning, gpu.Pointer);
                (quiet, quietReason, performance, performanceReason) = ReadPresets(tuning, gpu.Pointer);
            }
        }
        finally
        {
            AdlxNative.Release(tuning);
        }

        bool hasTuning = tuning != IntPtr.Zero;
        int writable = new[] { core, memory, power, fan }.Count(control => control.IsSupported);
        GpuTuningSupportLevel level = writable == 0
            ? GpuTuningSupportLevel.MonitoringOnly
            : writable < 4
                ? GpuTuningSupportLevel.PartialSupport
                : GpuTuningSupportLevel.TuningSupported;

        return new GpuTuningSnapshot
        {
            Device = new GpuTuningDevice
            {
                Id = gpu.Id,
                DisplayName = gpu.Name,
                Vendor = "AMD",
                HardwareClass = gpu.HardwareClass,
                SupportLevel = level,
                SupportReason = level == GpuTuningSupportLevel.MonitoringOnly
                    ? hasTuning ? "ADLX reported no writable tuning controls for this GPU." : "ADLX GPU tuning services are unavailable."
                    : string.Empty,
                ProviderKey = ProviderKey,
            },
            Stats = stats,
            ApiStatusMessage = core.IsSupported || memory.IsSupported
                ? "ADLX clock settings are maximum frequencies in MHz. Live clocks vary with load."
                : string.Empty,
            CoreClock = core,
            MemoryClock = memory,
            PowerLimit = power,
            TemperatureTarget = temp,
            FanSpeed = fan,
            QuietPresetSupported = quiet,
            PerformancePresetSupported = performance,
            QuietPresetLockReason = quiet ? string.Empty : quietReason,
            PerformancePresetLockReason = performance ? string.Empty : performanceReason,
            FanAutomaticSupported = fanAuto,
            FanManualSupported = fanManual,
            FanCurveSupported = fanCurve,
            FanCurveLockReason = fanCurve ? string.Empty : fanCurveReason,
            CurrentFanMode = fanMode,
        };
    }

    private static GpuTuningLiveStats ReadMetrics(AdlxSession session, IntPtr gpu)
    {
        IntPtr perf = IntPtr.Zero;
        IntPtr support = IntPtr.Zero;
        IntPtr metrics = IntPtr.Zero;
        try
        {
            int result = AdlxNative.GetMethod<AdlxNative.SystemGetPerformanceMonitoringServicesFn>(session.System, 9)(session.System, out perf);
            if (!AdlxNative.Succeeded(result) || perf == IntPtr.Zero)
            {
                return new GpuTuningLiveStats();
            }

            AdlxNative.GetMethod<AdlxNative.PerfGetSupportedFn>(perf, 21)(perf, gpu, out support);
            result = AdlxNative.GetMethod<AdlxNative.PerfGetCurrentGpuMetricsFn>(perf, 18)(perf, gpu, out metrics);
            if (!AdlxNative.Succeeded(result) || metrics == IntPtr.Zero)
            {
                return new GpuTuningLiveStats();
            }

            return new GpuTuningLiveStats
            {
                CoreClock = ReadMetricInt(support, metrics, 4, 5, "MHz"),
                MemoryClock = ReadMetricInt(support, metrics, 5, 6, "MHz"),
                Temperature = ReadMetricDouble(support, metrics, 6, 7, "°C"),
                Power = ReadMetricDouble(support, metrics, 8, 9, "W"),
                Fan = ReadMetricInt(support, metrics, 10, 11, "RPM"),
            };
        }
        catch
        {
            return new GpuTuningLiveStats();
        }
        finally
        {
            AdlxNative.Release(metrics);
            AdlxNative.Release(support);
            AdlxNative.Release(perf);
        }
    }

    private static string ReadMetricInt(IntPtr support, IntPtr metrics, int supportIndex, int metricsIndex, string unit)
    {
        try
        {
            if (support != IntPtr.Zero)
            {
                int supportedResult = AdlxNative.GetMethod<AdlxNative.GetSupportedFlagFn>(support, supportIndex)(support, out byte supported);
                if (!AdlxNative.Succeeded(supportedResult) || supported == 0)
                {
                    return "—";
                }
            }

            int result = AdlxNative.GetMethod<AdlxNative.MetricsGetIntFn>(metrics, metricsIndex)(metrics, out int value);
            return AdlxNative.Succeeded(result) ? $"{value.ToString(CultureInfo.CurrentCulture)} {unit}" : "—";
        }
        catch
        {
            return "—";
        }
    }

    private static string ReadMetricDouble(IntPtr support, IntPtr metrics, int supportIndex, int metricsIndex, string unit)
    {
        try
        {
            if (support != IntPtr.Zero)
            {
                int supportedResult = AdlxNative.GetMethod<AdlxNative.GetSupportedFlagFn>(support, supportIndex)(support, out byte supported);
                if (!AdlxNative.Succeeded(supportedResult) || supported == 0)
                {
                    return "—";
                }
            }

            int result = AdlxNative.GetMethod<AdlxNative.MetricsGetDoubleFn>(metrics, metricsIndex)(metrics, out double value);
            return AdlxNative.Succeeded(result)
                ? $"{value.ToString("0.#", CultureInfo.CurrentCulture)} {unit}"
                : "—";
        }
        catch
        {
            return "—";
        }
    }

    private static GpuTuningControl ReadGfx(IntPtr tuning, IntPtr gpu)
    {
        if (!IsSupported(tuning, gpu, 8))
        {
            return GpuTuningControl.Locked("The driver reports that manual graphics tuning is not supported.");
        }

        IntPtr manual = IntPtr.Zero;
        IntPtr gfx = IntPtr.Zero;
        try
        {
            int result = AdlxNative.GetMethod<AdlxNative.TuningGetInterfaceFn>(tuning, 14)(tuning, gpu, out manual);
            if (!AdlxNative.Succeeded(result) || manual == IntPtr.Zero)
            {
                return GpuTuningControl.Locked("ADLX could not open manual graphics tuning.");
            }

            bool hasDefaults = AdlxNative.TryQueryInterface(manual, "IADLXManualGraphicsTuning2_1", out gfx);
            if (!hasDefaults && !AdlxNative.TryQueryInterface(manual, "IADLXManualGraphicsTuning2", out gfx))
            {
                return AccessClockStates(manual, "Graphics");
            }

            result = AdlxNative.GetMethod<AdlxNative.GetRangeFn>(gfx, 6)(gfx, out AdlxNative.AdlxIntRange range);
            if (!AdlxNative.Succeeded(result) || range.MaxValue <= range.MinValue)
            {
                return GpuTuningControl.Locked("The driver did not report a usable GPU max-frequency range.");
            }

            result = AdlxNative.GetMethod<AdlxNative.GetIntFn>(gfx, 7)(gfx, out int current);
            if (!AdlxNative.Succeeded(result))
            {
                return GpuTuningControl.Locked("The driver did not report the current GPU max frequency.");
            }

            int defaultValue = current;
            if (hasDefaults)
            {
                AdlxNative.GetMethod<AdlxNative.GetIntFn>(gfx, 13)(gfx, out defaultValue);
            }

            return new GpuTuningControl
            {
                IsSupported = true,
                Min = range.MinValue,
                Max = range.MaxValue,
                Step = range.Step <= 0 ? 1 : range.Step,
                Value = current,
                DefaultValue = defaultValue,
                Unit = "MHz",
            };
        }
        catch (Exception exception)
        {
            return GpuTuningControl.Locked(exception.Message);
        }
        finally
        {
            AdlxNative.Release(gfx);
            AdlxNative.Release(manual);
        }
    }

    private static GpuTuningControl ReadVram(IntPtr tuning, IntPtr gpu)
    {
        if (!IsSupported(tuning, gpu, 9))
        {
            return GpuTuningControl.Locked("The driver reports that manual VRAM tuning is not supported.");
        }

        IntPtr manual = IntPtr.Zero;
        IntPtr vram = IntPtr.Zero;
        try
        {
            int result = AdlxNative.GetMethod<AdlxNative.TuningGetInterfaceFn>(tuning, 15)(tuning, gpu, out manual);
            if (!AdlxNative.Succeeded(result) || manual == IntPtr.Zero)
            {
                return GpuTuningControl.Locked("ADLX could not open manual VRAM tuning.");
            }

            bool hasDefault = AdlxNative.TryQueryInterface(manual, "IADLXManualVRAMTuning2_1", out vram);
            if (!hasDefault && !AdlxNative.TryQueryInterface(manual, "IADLXManualVRAMTuning2", out vram))
            {
                return AccessClockStates(manual, "VRAM");
            }

            result = AdlxNative.GetMethod<AdlxNative.GetRangeFn>(vram, 7)(vram, out AdlxNative.AdlxIntRange range);
            if (!AdlxNative.Succeeded(result) || range.MaxValue <= range.MinValue)
            {
                return GpuTuningControl.Locked("The driver did not report a usable VRAM frequency range.");
            }

            result = AdlxNative.GetMethod<AdlxNative.GetIntFn>(vram, 8)(vram, out int current);
            if (!AdlxNative.Succeeded(result))
            {
                return GpuTuningControl.Locked("The driver did not report the current VRAM frequency.");
            }

            int defaultValue = current;
            if (hasDefault)
            {
                AdlxNative.GetMethod<AdlxNative.GetIntFn>(vram, 10)(vram, out defaultValue);
            }

            return new GpuTuningControl
            {
                IsSupported = true,
                Min = range.MinValue,
                Max = range.MaxValue,
                Step = range.Step <= 0 ? 1 : range.Step,
                Value = current,
                DefaultValue = defaultValue,
                Unit = "MHz",
            };
        }
        catch (Exception exception)
        {
            return GpuTuningControl.Locked(exception.Message);
        }
        finally
        {
            AdlxNative.Release(vram);
            AdlxNative.Release(manual);
        }
    }

    private static GpuTuningControl ReadPower(IntPtr tuning, IntPtr gpu)
    {
        if (!IsSupported(tuning, gpu, 11))
        {
            return GpuTuningControl.Locked("The driver reports that manual power tuning is not supported.");
        }

        IntPtr manual = IntPtr.Zero;
        IntPtr power = IntPtr.Zero;
        try
        {
            int result = AdlxNative.GetMethod<AdlxNative.TuningGetInterfaceFn>(tuning, 17)(tuning, gpu, out manual);
            if (!AdlxNative.Succeeded(result) || manual == IntPtr.Zero)
            {
                return GpuTuningControl.Locked("ADLX could not open manual power tuning.");
            }

            bool hasDefault = AdlxNative.TryQueryInterface(manual, "IADLXManualPowerTuning1", out power);
            if (!hasDefault && !AdlxNative.TryQueryInterface(manual, "IADLXManualPowerTuning", out power))
            {
                return GpuTuningControl.Locked("This driver does not expose IADLXManualPowerTuning.");
            }

            result = AdlxNative.GetMethod<AdlxNative.GetRangeFn>(power, 3)(power, out AdlxNative.AdlxIntRange range);
            if (!AdlxNative.Succeeded(result) || range.MaxValue <= range.MinValue)
            {
                return GpuTuningControl.Locked("The driver did not report a usable power-limit range.");
            }

            result = AdlxNative.GetMethod<AdlxNative.GetIntFn>(power, 4)(power, out int current);
            if (!AdlxNative.Succeeded(result))
            {
                return GpuTuningControl.Locked("The driver did not report the current power limit.");
            }

            int defaultValue = current;
            if (hasDefault)
            {
                AdlxNative.GetMethod<AdlxNative.GetIntFn>(power, 10)(power, out defaultValue);
            }

            return new GpuTuningControl
            {
                IsSupported = true,
                Min = range.MinValue,
                Max = range.MaxValue,
                Step = range.Step <= 0 ? 1 : range.Step,
                Value = current,
                DefaultValue = defaultValue,
                Unit = "%",
            };
        }
        catch (Exception exception)
        {
            return GpuTuningControl.Locked(exception.Message);
        }
        finally
        {
            AdlxNative.Release(power);
            AdlxNative.Release(manual);
        }
    }

    private static (GpuTuningControl Fan, bool Auto, bool Manual, bool Curve, string CurveReason, GpuFanMode Mode) ReadFan(IntPtr tuning, IntPtr gpu)
    {
        GpuTuningControl locked = GpuTuningControl.Locked("The driver reports that manual fan tuning is not supported.");
        if (!IsSupported(tuning, gpu, 10))
        {
            return (locked, false, false, false, locked.LockReason, GpuFanMode.Automatic);
        }

        IntPtr manual = IntPtr.Zero;
        IntPtr fan = IntPtr.Zero;
        try
        {
            int result = AdlxNative.GetMethod<AdlxNative.TuningGetInterfaceFn>(tuning, 16)(tuning, gpu, out manual);
            if (!AdlxNative.Succeeded(result) || manual == IntPtr.Zero)
            {
                locked = GpuTuningControl.Locked("ADLX could not open manual fan tuning.");
                return (locked, false, false, false, locked.LockReason, GpuFanMode.Automatic);
            }

            bool hasDefaults = AdlxNative.TryQueryInterface(manual, "IADLXManualFanTuning1", out fan);
            if (!hasDefaults && !AdlxNative.TryQueryInterface(manual, "IADLXManualFanTuning", out fan))
            {
                locked = GpuTuningControl.Locked("This driver does not expose IADLXManualFanTuning.");
                return (locked, false, false, false, locked.LockReason, GpuFanMode.Automatic);
            }

            result = AdlxNative.GetMethod<AdlxNative.GetSupportedFlagFn>(fan, 19)(fan, out byte target);
            if (AdlxNative.Succeeded(result) && target != 0 &&
                AdlxNative.Succeeded(AdlxNative.GetMethod<AdlxNative.GetRangeFn>(fan, 20)(fan, out var range)) &&
                range.MaxValue > range.MinValue &&
                AdlxNative.Succeeded(AdlxNative.GetMethod<AdlxNative.GetIntFn>(fan, 21)(fan, out int current)))
            {
                int stock = current;
                bool canRestore = hasDefaults &&
                    AdlxNative.Succeeded(AdlxNative.GetMethod<AdlxNative.GetIntFn>(fan, 26)(fan, out stock));
                var control = new GpuTuningControl
                {
                    IsSupported = true, Min = range.MinValue, Max = range.MaxValue,
                    Step = Math.Max(1, range.Step), Value = current,
                    DefaultValue = canRestore ? stock : current, Unit = "RPM",
                };
                return (control, canRestore, true, false, "ADLX target speed in RPM.",
                    canRestore && current == stock ? GpuFanMode.Automatic : GpuFanMode.Manual);
            }

            var curve = AccessLastState(fan, 3, "Fan", null);
            return (curve, false, false, curve.IsSupported,
                curve.IsSupported ? "Adjusts fan speed at the hottest curve point only." : curve.LockReason,
                curve.IsSupported ? GpuFanMode.CustomCurve : GpuFanMode.Automatic);
        }
        catch (Exception exception)
        {
            locked = GpuTuningControl.Locked(exception.Message);
            return (locked, false, false, false, locked.LockReason, GpuFanMode.Automatic);
        }
        finally
        {
            AdlxNative.Release(fan);
            AdlxNative.Release(manual);
        }
    }

    private static (bool Quiet, string QuietReason, bool Performance, string PerformanceReason) ReadPresets(
        IntPtr tuning,
        IntPtr gpu)
    {
        bool quiet = false;
        bool performance = false;
        string quietReason = "Quiet preset tuning is not supported on this GPU.";
        string performanceReason = "Performance preset tuning is not supported on this GPU.";

        if (IsSupported(tuning, gpu, 7))
        {
            IntPtr presetInterface = IntPtr.Zero;
            IntPtr preset = IntPtr.Zero;
            try
            {
                int result = AdlxNative.GetMethod<AdlxNative.TuningGetInterfaceFn>(tuning, 13)(tuning, gpu, out presetInterface);
                if (AdlxNative.Succeeded(result) &&
                    presetInterface != IntPtr.Zero &&
                    AdlxNative.TryQueryInterface(presetInterface, "IADLXGPUPresetTuning", out preset))
                {
                    result = AdlxNative.GetMethod<AdlxNative.GetSupportedFlagFn>(preset, 4)(preset, out byte quietFlag);
                    quiet = AdlxNative.Succeeded(result) && quietFlag != 0;
                    result = AdlxNative.GetMethod<AdlxNative.GetSupportedFlagFn>(preset, 6)(preset, out byte turboFlag);
                    bool turbo = AdlxNative.Succeeded(result) && turboFlag != 0;
                    result = AdlxNative.GetMethod<AdlxNative.GetSupportedFlagFn>(preset, 7)(preset, out byte rageFlag);
                    bool rage = AdlxNative.Succeeded(result) && rageFlag != 0;
                    performance = turbo || rage;
                    if (quiet)
                    {
                        quietReason = string.Empty;
                    }

                    if (performance)
                    {
                        performanceReason = string.Empty;
                    }
                }
            }
            finally
            {
                AdlxNative.Release(preset);
                AdlxNative.Release(presetInterface);
            }
        }

        return (quiet, quietReason, performance, performanceReason);
    }

    private static GpuTuningWriteResult ApplyPreset(IntPtr tuning, IntPtr gpu, GpuTunerPreset preset)
    {
        IntPtr presetInterface = IntPtr.Zero;
        IntPtr presetObj = IntPtr.Zero;
        try
        {
            int result = AdlxNative.GetMethod<AdlxNative.TuningGetInterfaceFn>(tuning, 13)(tuning, gpu, out presetInterface);
            if (!AdlxNative.Succeeded(result) ||
                presetInterface == IntPtr.Zero ||
                !AdlxNative.TryQueryInterface(presetInterface, "IADLXGPUPresetTuning", out presetObj))
            {
                return GpuTuningWriteResult.Fail("ADLX preset tuning is unavailable.");
            }

            int methodIndex = preset == GpuTunerPreset.Quiet ? 14 : 16;
            if (preset == GpuTunerPreset.Performance)
            {
                result = AdlxNative.GetMethod<AdlxNative.GetSupportedFlagFn>(presetObj, 6)(presetObj, out byte turboFlag);
                if (!AdlxNative.Succeeded(result) || turboFlag == 0)
                {
                    methodIndex = 17;
                }
            }

            result = AdlxNative.GetMethod<AdlxNative.VoidThisFn>(presetObj, methodIndex)(presetObj);
            if (result == AdlxNative.AdlxResetNeeded)
            {
                return GpuTuningWriteResult.Fail("ADLX requires a factory reset before this preset can be applied.");
            }

            return AdlxNative.Succeeded(result)
                ? GpuTuningWriteResult.Ok()
                : GpuTuningWriteResult.Fail($"ADLX preset write failed ({result}).");
        }
        finally
        {
            AdlxNative.Release(presetObj);
            AdlxNative.Release(presetInterface);
        }
    }

    internal static void ApplyManual(IntPtr tuning, IntPtr gpu, GpuTuningApplyRequest request, List<string> failures)
    {
        var writes = new List<(string Name, int Value, Action Write, Func<GpuTuningControl> Read)>();
        void Prepare(string name, double? requested, GpuTuningControl control, Action<int> write, Func<GpuTuningControl> read)
        {
            if (requested is not double value || value == control.Value && control.IsSupported) return;
            if (!control.IsSupported || !double.IsFinite(value) || value < control.Min || value > control.Max ||
                (value - control.Min) % control.Step != 0)
            {
                failures.Add($"{name}: {(!control.IsSupported ? control.LockReason : "value outside ADLX range or step.")}");
                return;
            }
            writes.Add((name, (int)value, () => write((int)value), read));
        }

        if (request.CoreClock.HasValue)
            Prepare("Core", request.CoreClock, ReadGfx(tuning, gpu),
                value => WriteGfx(tuning, gpu, value, failures), () => ReadGfx(tuning, gpu));
        if (request.MemoryClock.HasValue)
            Prepare("VRAM", request.MemoryClock, ReadVram(tuning, gpu),
                value => WriteVram(tuning, gpu, value, failures), () => ReadVram(tuning, gpu));
        if (request.PowerLimit.HasValue)
            Prepare("Power", request.PowerLimit, ReadPower(tuning, gpu),
                value => WritePower(tuning, gpu, value, failures), () => ReadPower(tuning, gpu));
        if (request.FanSpeed.HasValue || request.FanMode != GpuFanMode.Automatic)
        {
            var fan = ReadFan(tuning, gpu);
            bool supported = request.FanMode switch
            {
                GpuFanMode.Automatic => fan.Auto,
                GpuFanMode.Manual => fan.Manual,
                GpuFanMode.CustomCurve => fan.Curve,
                _ => false,
            };
            if (!supported || request.FanSpeed is null)
                failures.Add("ADLX cannot apply this fan mode or speed.");
            else
                Prepare("Fan", request.FanMode == GpuFanMode.Automatic ? fan.Fan.DefaultValue : request.FanSpeed,
                    fan.Fan, value => WriteFan(tuning, gpu, request.FanMode, value, failures), () => ReadFan(tuning, gpu).Fan);
        }

        if (failures.Count != 0) return;
        foreach (var item in writes)
        {
            item.Write();
            if (failures.Count != 0) return;
        }

        // Read configured limits, not instantaneous clocks under load.
        foreach (var item in writes)
        {
            var actual = item.Read();
            for (int retry = 0; retry < 3 && (!actual.IsSupported || actual.Value != item.Value); retry++)
            {
                Thread.Sleep(100);
                actual = item.Read();
            }
            if (!actual.IsSupported || actual.Value != item.Value)
                failures.Add($"ADLX {item.Name}: requested {item.Value}, read back {(actual.IsSupported ? actual.Value.ToString() : actual.LockReason)}.");
        }
    }

    private static void WriteGfx(IntPtr tuning, IntPtr gpu, int value, List<string> failures)
    {
        IntPtr manual = IntPtr.Zero;
        IntPtr gfx = IntPtr.Zero;
        try
        {
            int result = AdlxNative.GetMethod<AdlxNative.TuningGetInterfaceFn>(tuning, 14)(tuning, gpu, out manual);
            if (!AdlxNative.Succeeded(result) ||
                (!AdlxNative.TryQueryInterface(manual, "IADLXManualGraphicsTuning2_1", out gfx) &&
                 !AdlxNative.TryQueryInterface(manual, "IADLXManualGraphicsTuning2", out gfx)))
            {
                var state = AccessClockStates(manual, "Graphics", value);
                if (!state.IsSupported) failures.Add(state.LockReason);
                return;
            }

            result = AdlxNative.GetMethod<AdlxNative.SetIntFn>(gfx, 8)(gfx, value);
            if (!AdlxNative.Succeeded(result))
            {
                failures.Add($"Core clock write failed ({result}).");
            }
        }
        catch (Exception exception)
        {
            failures.Add(exception.Message);
        }
        finally
        {
            AdlxNative.Release(gfx);
            AdlxNative.Release(manual);
        }
    }

    private static void WriteVram(IntPtr tuning, IntPtr gpu, int value, List<string> failures)
    {
        IntPtr manual = IntPtr.Zero;
        IntPtr vram = IntPtr.Zero;
        try
        {
            int result = AdlxNative.GetMethod<AdlxNative.TuningGetInterfaceFn>(tuning, 15)(tuning, gpu, out manual);
            if (!AdlxNative.Succeeded(result) ||
                (!AdlxNative.TryQueryInterface(manual, "IADLXManualVRAMTuning2_1", out vram) &&
                 !AdlxNative.TryQueryInterface(manual, "IADLXManualVRAMTuning2", out vram)))
            {
                var state = AccessClockStates(manual, "VRAM", value);
                if (!state.IsSupported) failures.Add(state.LockReason);
                return;
            }

            result = AdlxNative.GetMethod<AdlxNative.SetIntFn>(vram, 9)(vram, value);
            if (!AdlxNative.Succeeded(result))
            {
                failures.Add($"Memory clock write failed ({result}).");
            }
        }
        catch (Exception exception)
        {
            failures.Add(exception.Message);
        }
        finally
        {
            AdlxNative.Release(vram);
            AdlxNative.Release(manual);
        }
    }

    private static void WritePower(IntPtr tuning, IntPtr gpu, int value, List<string> failures)
    {
        IntPtr manual = IntPtr.Zero;
        IntPtr power = IntPtr.Zero;
        try
        {
            int result = AdlxNative.GetMethod<AdlxNative.TuningGetInterfaceFn>(tuning, 17)(tuning, gpu, out manual);
            if (!AdlxNative.Succeeded(result) ||
                (!AdlxNative.TryQueryInterface(manual, "IADLXManualPowerTuning1", out power) &&
                 !AdlxNative.TryQueryInterface(manual, "IADLXManualPowerTuning", out power)))
            {
                failures.Add("Power limit write is unavailable.");
                return;
            }

            result = AdlxNative.GetMethod<AdlxNative.SetIntFn>(power, 5)(power, value);
            if (!AdlxNative.Succeeded(result))
            {
                failures.Add($"Power limit write failed ({result}).");
            }
        }
        catch (Exception exception)
        {
            failures.Add(exception.Message);
        }
        finally
        {
            AdlxNative.Release(power);
            AdlxNative.Release(manual);
        }
    }

    private static void WriteFan(IntPtr tuning, IntPtr gpu, GpuFanMode mode, int value, List<string> failures)
    {
        IntPtr manual = IntPtr.Zero;
        IntPtr fan = IntPtr.Zero;
        try
        {
            int result = AdlxNative.GetMethod<AdlxNative.TuningGetInterfaceFn>(tuning, 16)(tuning, gpu, out manual);
            if (!AdlxNative.Succeeded(result) ||
                (!AdlxNative.TryQueryInterface(manual, "IADLXManualFanTuning1", out fan) &&
                 !AdlxNative.TryQueryInterface(manual, "IADLXManualFanTuning", out fan)))
            {
                failures.Add($"ADLX fan tuning unavailable ({result}).");
                return;
            }

            if (mode == GpuFanMode.CustomCurve)
            {
                var curve = AccessLastState(fan, 3, "Fan", value);
                if (!curve.IsSupported) failures.Add(curve.LockReason);
                return;
            }

            result = AdlxNative.GetMethod<AdlxNative.SetIntFn>(fan, 22)(fan, value);
            if (!AdlxNative.Succeeded(result)) failures.Add($"Target fan speed write failed ({result}).");
        }
        finally
        {
            AdlxNative.Release(fan);
            AdlxNative.Release(manual);
        }
    }

    private static GpuTuningControl AccessClockStates(IntPtr manual, string kind, int? requested = null)
    {
        if (!AdlxNative.TryQueryInterface(manual, $"IADLXManual{kind}Tuning1", out var states))
            return GpuTuningControl.Locked($"No compatible ADLX {kind} tuning interface.");

        try
        {
            return AccessLastState(states, kind == "Graphics" ? 3 : 7, kind, requested);
        }
        finally
        {
            AdlxNative.Release(states);
        }
    }

    // IGPUManualGFXTuning.h, IGPUManualVRAMTuning.h and IGPUManualFanTuning.h
    // share the range, current list, empty list, validate and commit sequence.
    internal static GpuTuningControl AccessLastState(IntPtr source, int first, string kind, int? requested)
    {
        IntPtr list = IntPtr.Zero;
        IntPtr state = IntPtr.Zero;
        IntPtr previous = IntPtr.Zero;
        GpuTuningControl Error(string detail) => GpuTuningControl.Locked($"ADLX {kind}: {detail}");
        try
        {
            int result = AdlxNative.GetMethod<AdlxNative.GetRangesFn>(source, first)(source, out var range, out _);
            if (!AdlxNative.Succeeded(result) || range.MaxValue <= range.MinValue)
                return Error($"invalid range ({result}).");

            result = AdlxNative.GetMethod<AdlxNative.GetStatesFn>(source, first + 1)(source, out list);
            if (!AdlxNative.Succeeded(result) || list == IntPtr.Zero) return Error($"cannot read states ({result}).");
            uint count = AdlxNative.GetMethod<AdlxNative.ListSizeFn>(list, 3)(list);
            if (count == 0) return Error("empty state list.");

            var at = AdlxNative.GetMethod<AdlxNative.StateListAtFn>(list, 11);
            result = at(list, count - 1, out state);
            if (!AdlxNative.Succeeded(result) || state == IntPtr.Zero) return Error($"missing final state ({result}).");
            result = AdlxNative.GetMethod<AdlxNative.GetIntFn>(state, 3)(state, out int current);
            if (!AdlxNative.Succeeded(result)) return Error($"cannot read final state ({result}).");

            int step = Math.Max(1, range.Step);
            int min = range.MinValue;
            if (count > 1)
            {
                result = at(list, count - 2, out previous);
                if (!AdlxNative.Succeeded(result) || previous == IntPtr.Zero ||
                    !AdlxNative.Succeeded(AdlxNative.GetMethod<AdlxNative.GetIntFn>(previous, 3)(previous, out int lower)))
                    return Error("cannot read preceding state.");
                if (lower > min) min += (int)Math.Ceiling((lower - (double)min) / step) * step;
            }
            if (min >= range.MaxValue || current < min || current > range.MaxValue)
                return Error("no usable final state range.");

            if (requested is int value && value != current)
            {
                if (value < min || value > range.MaxValue || (value - min) % step != 0)
                    return Error("value outside driver range or step.");
                result = AdlxNative.GetMethod<AdlxNative.SetIntFn>(state, 4)(state, value);
                if (!AdlxNative.Succeeded(result)) return Error($"cannot edit final state ({result}).");
                result = AdlxNative.GetMethod<AdlxNative.ValidateStatesFn>(source, first + 3)(source, list, out int invalid);
                if (!AdlxNative.Succeeded(result) || invalid != -1)
                    return Error($"driver rejected state {invalid} ({result}).");
                result = AdlxNative.GetMethod<AdlxNative.SetStatesFn>(source, first + 4)(source, list);
                if (!AdlxNative.Succeeded(result)) return Error($"state write failed ({result}).");
            }

            return new GpuTuningControl
            {
                IsSupported = true, Min = min, Max = range.MaxValue, Step = step,
                Value = requested ?? current, DefaultValue = current, Unit = kind == "Fan" ? "%" : "MHz",
            };
        }
        finally
        {
            AdlxNative.Release(previous);
            AdlxNative.Release(state);
            AdlxNative.Release(list);
        }
    }

    private static GpuTuningWriteResult ResetGpu(AdlxSession session, AdlxGpuHandle gpu)
    {
        IntPtr tuning = IntPtr.Zero;
        try
        {
            if (!TryGetTuningServices(session, out tuning))
            {
                return GpuTuningWriteResult.Fail("ADLX GPU tuning services are unavailable.");
            }

            int result = AdlxNative.GetMethod<AdlxNative.TuningResetToFactoryFn>(tuning, 5)(tuning, gpu.Pointer);
            return AdlxNative.Succeeded(result)
                ? GpuTuningWriteResult.Ok()
                : GpuTuningWriteResult.Fail($"ADLX factory reset failed ({result}).");
        }
        finally
        {
            AdlxNative.Release(tuning);
        }
    }

    private static bool TryGetTuningServices(AdlxSession session, out IntPtr tuning)
    {
        tuning = IntPtr.Zero;
        int result = AdlxNative.GetMethod<AdlxNative.SystemGetGpuTuningServicesFn>(session.System, 8)(session.System, out tuning);
        return AdlxNative.Succeeded(result) && tuning != IntPtr.Zero;
    }

    private static bool IsSupported(IntPtr tuning, IntPtr gpu, int methodIndex)
    {
        try
        {
            int result = AdlxNative.GetMethod<AdlxNative.TuningIsSupportedFn>(tuning, methodIndex)(tuning, gpu, out byte supported);
            return AdlxNative.Succeeded(result) && supported != 0;
        }
        catch
        {
            return false;
        }
    }

    private static List<AdlxGpuHandle> EnumerateGpus(AdlxSession session)
    {
        List<AdlxGpuHandle> gpus = [];
        IntPtr list = IntPtr.Zero;
        try
        {
            int result = AdlxNative.GetMethod<AdlxNative.SystemGetGpusFn>(session.System, 1)(session.System, out list);
            if (!AdlxNative.Succeeded(result) || list == IntPtr.Zero)
            {
                return gpus;
            }

            uint size = AdlxNative.GetMethod<AdlxNative.ListSizeFn>(list, 3)(list);
            for (uint i = 0; i < size; i++)
            {
                result = AdlxNative.GetMethod<AdlxNative.GpuListAtFn>(list, 11)(list, i, out IntPtr gpuPtr);
                if (!AdlxNative.Succeeded(result) || gpuPtr == IntPtr.Zero)
                {
                    continue;
                }

                gpus.Add(AdlxGpuHandle.FromPointer(gpuPtr));
            }
        }
        finally
        {
            AdlxNative.Release(list);
        }

        return gpus;
    }

    private static AdlxGpuHandle? FindGpu(AdlxSession session, string deviceId)
    {
        var devices = EnumerateGpus(session);
        var match = devices.FirstOrDefault(gpu => string.Equals(gpu.Id, deviceId, StringComparison.OrdinalIgnoreCase));
        foreach (var gpu in devices)
        {
            if (gpu != match) gpu.Dispose();
        }
        return match;
    }

    private static GpuTuningSnapshot MonitoringSnapshot(string deviceId, string reason) => new()
    {
        Device = new GpuTuningDevice
        {
            Id = deviceId,
            DisplayName = deviceId,
            Vendor = "AMD",
            HardwareClass = GpuHardwareClass.Unknown,
            SupportLevel = GpuTuningSupportLevel.MonitoringOnly,
            SupportReason = reason,
            ProviderKey = "amd",
        },
        ApiStatusMessage = reason,
    };

    private sealed class AdlxGpuHandle : IDisposable
    {
        public IntPtr Pointer { get; private set; }
        public string Id { get; private set; } = string.Empty;
        public string Name { get; private set; } = "AMD GPU";
        public GpuHardwareClass HardwareClass { get; private set; }
        public bool IsDiscrete => HardwareClass == GpuHardwareClass.Discrete;
        public string WriteLockReason => GpuTuningCapabilityPolicy.LockReasonFor(HardwareClass, "AMD");

        public static AdlxGpuHandle FromPointer(IntPtr pointer)
        {
            string name = "AMD GPU";
            string pnp = string.Empty;
            int uniqueId = 0;
            GpuHardwareClass hardwareClass = GpuHardwareClass.Unknown;
            try
            {
                if (AdlxNative.Succeeded(AdlxNative.GetMethod<AdlxNative.GpuStringFn>(pointer, 7)(pointer, out IntPtr namePtr)))
                {
                    name = AdlxNative.ReadAnsi(namePtr) ?? name;
                }

                if (AdlxNative.Succeeded(AdlxNative.GetMethod<AdlxNative.GpuStringFn>(pointer, 9)(pointer, out IntPtr pnpPtr)))
                {
                    pnp = AdlxNative.ReadAnsi(pnpPtr) ?? string.Empty;
                }

                AdlxNative.GetMethod<AdlxNative.GpuUniqueIdFn>(pointer, 18)(pointer, out uniqueId);
                hardwareClass = ReadHardwareClass(pointer);
            }
            catch
            {
                // Keep fallback identity.
            }

            return new AdlxGpuHandle
            {
                Pointer = pointer,
                Name = name,
                Id = string.IsNullOrWhiteSpace(pnp) ? $"amd:{uniqueId}" : pnp,
                HardwareClass = hardwareClass,
            };
        }

        private static GpuHardwareClass ReadHardwareClass(IntPtr pointer)
        {
            try
            {
                int result = AdlxNative.GetMethod<AdlxNative.GpuTypeFn>(pointer, 5)(pointer, out int gpuType);
                if (!AdlxNative.Succeeded(result))
                {
                    return GpuHardwareClass.Unknown;
                }

                return gpuType switch
                {
                    1 => GpuHardwareClass.Integrated,
                    2 => GpuHardwareClass.Discrete,
                    _ => GpuHardwareClass.Unknown,
                };
            }
            catch
            {
                return GpuHardwareClass.Unknown;
            }
        }

        public void Dispose()
        {
            AdlxNative.Release(Pointer);
            Pointer = IntPtr.Zero;
        }
    }
}
