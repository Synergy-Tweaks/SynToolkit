#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SynToolkit.Models.GpuTuning;
using static SynToolkit.Services.GpuTuning.AdlNative;

namespace SynToolkit.Services.GpuTuning;

internal sealed class AdlGpuTuningProvider : IGpuTuningProvider, IDisposable
{
    private readonly object gate = new();
    private IntPtr context;
    private const int Auto = 2, Manual = 3;
    public string ProviderKey => "adl";
    internal string? InitializationError { get; private set; }
    private sealed record Adapter(string Id, string Name, int Index);

    private Task<T> Run<T>(Func<T> operation, CancellationToken token) => Task.Run(() =>
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            return operation();
        }
    }, token);

    public void Dispose()
    {
        lock (gate)
        {
            if (context != IntPtr.Zero) ADL2_Main_Control_Destroy(context);
            context = IntPtr.Zero;
        }
    }

    private List<Adapter> Enumerate()
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            !File.Exists(Path.Combine(Environment.SystemDirectory, "atiadlxx.dll"))) return [];
        if (context == IntPtr.Zero)
        {
            int result = ADL2_Main_Control_Create(Allocator, 1, out var created);
            if (result != 0 || created == IntPtr.Zero) throw new InvalidOperationException($"ADL initialization failed ({result}).");
            context = created;
        }
        if (ADL2_Adapter_NumberOfAdapters_Get(context, out int count) != 0 || count is < 1 or > 256) return [];
        // Windows AdapterInfo contains six ADL_MAX_PATH strings and nine integers.
        const int size = 6 * 256 + 9 * sizeof(int);
        var data = new byte[size * count];
        if (ADL2_Adapter_AdapterInfo_Get(context, data, data.Length) != 0) return [];
        var adapters = new List<Adapter>();
        for (int offset = 0; offset < data.Length; offset += size)
        {
            int Number(int pos) => BitConverter.ToInt32(data, offset + pos);
            string Field(int pos) => Encoding.ASCII.GetString(data, offset + pos, 256).Split('\0')[0];
            if (Number(276) is not (1002 or 0x1002) || Number(792) == 0) continue;
            string id = $"adl:{Number(264)}:{Number(268)}:{Number(272)}:{Field(1312)}";
            if (!adapters.Any(a => a.Id == id)) adapters.Add(new(id, Field(280), Number(4)));
        }
        return adapters;
    }

    public Task<IReadOnlyList<GpuTuningDevice>> DiscoverAsync(CancellationToken cancellationToken = default) =>
        Run<IReadOnlyList<GpuTuningDevice>>(() =>
        {
            InitializationError = null;
            try { return Enumerate().Select(a => Read(a).Device).ToList(); }
            catch (Exception e) { InitializationError = e.Message; return []; }
        }, cancellationToken);

    private Adapter Find(string id) => Enumerate().FirstOrDefault(a => a.Id == id)
        ?? throw new InvalidOperationException("ADL adapter is no longer present.");

    public Task<GpuTuningSnapshot> ReadAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Run(() =>
        {
            try { return Read(Find(deviceId)); }
            catch (Exception e) { return Locked(new(deviceId, "AMD GPU", -1), e.Message); }
        }, cancellationToken);

    private static GpuTuningSnapshot Locked(Adapter a, string reason) => new()
    {
        Device = new() { Id = a.Id, DisplayName = a.Name, ProviderKey = "adl", Vendor = "AMD",
            SupportLevel = GpuTuningSupportLevel.MonitoringOnly, SupportReason = reason },
        ApiStatusMessage = reason,
    };

    private static int Optional(Func<int> call)
    {
        try { return call(); }
        catch (EntryPointNotFoundException) { return -8; }
    }

    // ADLODNCapabilitiesX2: count, feature mask, ten five-integer ranges.
    internal sealed class State
    {
        internal readonly int[] Caps = new int[52], Power = new int[3], Fan = new int[8];
        internal readonly int[][] Clocks = [[], []];
        internal bool PowerRead, FanRead;
        internal GpuTuningControl Range(int index, int flag, int current, string unit, int scale = 1, int floor = int.MinValue)
        {
            int pos = 2 + index * 5;
            int min = Caps[pos + 1], max = Caps[pos + 2], step = Math.Max(1, Caps[pos + 3]);
            if (floor > min) min += (int)Math.Ceiling((floor - (double)min) / step) * step;
            if ((Caps[1] & flag) == 0 || min >= max || current < min || current > max)
                return GpuTuningControl.Locked("ADL did not report an editable range.");
            return new() { IsSupported = true, Min = min / (double)scale, Max = max / (double)scale,
                Step = step / (double)scale, Value = current / (double)scale, DefaultValue = Caps[pos + 4] / (double)scale, Unit = unit };
        }

        internal static int Top(int[] levels)
        {
            if (levels.Length < 7 || levels[2] < 1 || levels[2] > (levels.Length - 3) / 4) return -1;
            for (int i = levels[2] - 1; i >= 0; i--)
                if (levels[5 + i * 4] > 0) return 3 + i * 4;
            return -1;
        }

        internal GpuTuningControl Clock(int domain)
        {
            var levels = Clocks[domain];
            int top = Top(levels);
            if (top < 0 || (levels[top + 3] & 1) == 0)
                return GpuTuningControl.Locked("ADL has no editable highest clock state.");
            int floor = 0;
            for (int i = 3; i < top; i += 4)
                if (levels[i + 2] > 0) floor = Math.Max(floor, levels[i]);
            return Range(domain, 1 << domain, levels[top], "MHz", 100, floor);
        }

        internal int[] ClockChange(int domain, double mhz)
        {
            var levels = (int[])Clocks[domain].Clone();
            levels[1] = Manual;
            levels[Top(levels)] = checked((int)Math.Round(mhz * 100));
            for (int i = 0; i < levels[2]; i++) levels[5 + 4 * i] = levels[5 + 4 * i] > 0 ? 1 : 0;
            return levels;
        }
    }

    private GpuTuningSnapshot Read(Adapter a, State? buffer = null)
    {
        var s = buffer ?? new State();
        int i = a.Index;
        int rc = ADL2_Overdrive_Caps(context, i, out int supported, out int enabled, out int version);
        string info = $"ADL Overdrive {version}, supported {supported}, enabled {enabled}, result {rc}.";
        if (rc != 0 || version != 7 || supported == 0) return Locked(a, info);
        int family = 0, valid = 0;
        bool discrete = Optional(() => ADL2_Adapter_ASICFamilyType_Get(context, i, out family, out valid)) == 0 &&
            (family & valid & 1) != 0 && (family & 2) == 0;
        var status = new int[18];
        bool live = Optional(() => ADL2_OverdriveN_PerformanceStatus_Get(context, i, status)) == 0;
        int temperature = 0;
        bool thermal = Optional(() => ADL2_OverdriveN_Temperature_Get(context, i, 1, out temperature)) == 0;
        s.FanRead = Optional(() => ADL2_OverdriveN_FanControl_Get(context, i, s.Fan)) == 0;
        s.PowerRead = Optional(() => ADL2_OverdriveN_PowerLimit_Get(context, i, s.Power)) == 0;
        int capsResult = Optional(() => ADL2_OverdriveN_CapabilitiesX2_Get(context, i, s.Caps));
        string reason = !discrete ? "ADL could not confirm a discrete GPU." :
            enabled == 0 ? "Overdrive is disabled by the driver." :
            capsResult != 0 ? $"OverdriveN capabilities unavailable ({capsResult})." : "";
        if (reason.Length != 0) s.Caps[1] = 0;
        if (s.Caps[0] is > 0 and <= 64)
        {
            for (int domain = 0; domain < 2; domain++)
            {
                if ((s.Caps[1] & (1 << domain)) == 0) continue;
                var levels = new int[3 + 4 * s.Caps[0]];
                levels[0] = levels.Length * sizeof(int);
                levels[2] = s.Caps[0];
                if (Optional(() => domain == 0 ? ADL2_OverdriveN_SystemClocksX2_Get(context, i, levels)
                    : ADL2_OverdriveN_MemoryClocksX2_Get(context, i, levels)) == 0) s.Clocks[domain] = levels;
            }
        }
        var core = s.Clock(0);
        var memory = s.Clock(1);
        var locked = GpuTuningControl.Locked("Unavailable through ADL OverdriveN.");
        var power = s.PowerRead ? s.Range(3, 1 << 9, s.Power[1], "%") : locked;
        var temp = s.PowerRead ? s.Range(4, 1 << 8, s.Power[2], "°C") : locked;
        var fan = s.FanRead && s.Fan[0] is Auto or Manual ? s.Range(6, 1 << 5, s.Fan[4], s.Caps[2 + 6 * 5 + 2] > 100 ? "RPM" : "%") : locked;
        int count = new[] { core, memory, power, temp, fan }.Count(c => c.IsSupported);
        if (count == 0 && reason.Length == 0) reason = "No editable OverdriveN ranges reported.";
        return new()
        {
            Device = new() { Id = a.Id, DisplayName = a.Name, Vendor = "AMD", ProviderKey = ProviderKey,
                HardwareClass = discrete ? GpuHardwareClass.Discrete : GpuHardwareClass.Unknown,
                SupportLevel = count == 0 ? GpuTuningSupportLevel.MonitoringOnly :
                    count == 5 ? GpuTuningSupportLevel.TuningSupported : GpuTuningSupportLevel.PartialSupport, SupportReason = reason },
            ApiStatusMessage = $"{info} {reason} Clock settings are highest enabled states in MHz.".Trim(),
            Stats = new() { CoreClock = live ? $"{status[0] / 100d} MHz" : "—",
                MemoryClock = live ? $"{status[1] / 100d} MHz" : "—",
                Temperature = thermal ? $"{temperature / 1000d:0.#} °C" : "—",
                Fan = s.FanRead && s.Fan[2] is 1 or 2 ? $"{s.Fan[3]} {(s.Fan[2] == 2 ? "RPM" : "%")}" : "—" },
            CoreClock = core, MemoryClock = memory, PowerLimit = power, TemperatureTarget = temp, FanSpeed = fan,
            FanManualSupported = fan.IsSupported, FanAutomaticSupported = fan.IsSupported,
            CurrentFanMode = fan.IsSupported && s.Fan[0] == Manual ? GpuFanMode.Manual : GpuFanMode.Automatic,
            FanCurveLockReason = "OverdriveN custom fan curves are unavailable.",
        };
    }

    public async Task<GpuTuningApplyRequest?> CaptureCurrentAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        var snapshot = await ReadAsync(deviceId, cancellationToken).ConfigureAwait(false);
        if (!snapshot.Device.CanWrite) return null;
        static double? Value(GpuTuningControl c) => c.IsSupported ? c.Value : null;
        return new()
        {
            DeviceId = deviceId, CoreClock = Value(snapshot.CoreClock), MemoryClock = Value(snapshot.MemoryClock),
            PowerLimit = Value(snapshot.PowerLimit), TemperatureTarget = Value(snapshot.TemperatureTarget),
            FanMode = snapshot.CurrentFanMode, FanSpeed = Value(snapshot.FanSpeed),
        };
    }

    public Task<GpuTuningWriteResult> ResetToStockAsync(string deviceId, CancellationToken cancellationToken = default) =>
        ApplyAsync(new() { DeviceId = deviceId, Preset = GpuTunerPreset.Stock }, cancellationToken);

    public Task<GpuTuningWriteResult> ApplyAsync(GpuTuningApplyRequest request, CancellationToken cancellationToken = default) =>
        Run(() =>
        {
            if (!GpuTuningAdmin.IsAdministrator()) return GpuTuningWriteResult.Fail(GpuTuningAdmin.AdminRequiredMessage);
            try
            {
                var adapter = Find(request.DeviceId);
                var state = new State();
                var before = Read(adapter, state);
                if (!before.Device.CanWrite) return GpuTuningWriteResult.Fail(before.Device.SupportReason);
                int i = adapter.Index;
                var writes = Prepare(state, before, request);
                foreach (var write in writes)
                {
                    int rc = write.Kind switch
                    {
                        Setting.Core => ADL2_OverdriveN_SystemClocksX2_Set(context, i, write.Data),
                        Setting.Memory => ADL2_OverdriveN_MemoryClocksX2_Set(context, i, write.Data),
                        Setting.Power => ADL2_OverdriveN_PowerLimit_Set(context, i, write.Data),
                        Setting.Fan => ADL2_OverdriveN_FanControl_Set(context, i, write.Data),
                        _ => throw new InvalidOperationException(),
                    };
                    if (rc != 0) return GpuTuningWriteResult.Fail($"OverdriveN {write.Kind} write failed ({rc}).");
                }
                if (writes.Count == 0) return GpuTuningWriteResult.Ok();
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(150);
                    var after = Read(adapter);
                    if (writes.All(w => w.Matches(after))) return GpuTuningWriteResult.Ok();
                }
                return GpuTuningWriteResult.Fail("OverdriveN did not confirm the requested settings.");
            }
            catch (Exception ex) { return GpuTuningWriteResult.Fail(ex.Message); }
        }, cancellationToken);

    internal enum Setting { Core, Memory, Power, Fan }
    internal sealed record Write(Setting Kind, int[] Data, Func<GpuTuningSnapshot, bool> Matches);

    internal static List<Write> Prepare(State state, GpuTuningSnapshot before, GpuTuningApplyRequest request)
    {
        if (request.Preset is not (GpuTunerPreset.Stock or GpuTunerPreset.Custom))
            throw new InvalidOperationException("Unsupported OverdriveN preset.");
        bool reset = request.Preset == GpuTunerPreset.Stock;
        var result = new List<Write>();
        static bool EqualsValue(GpuTuningControl c, double value) => c.IsSupported && Math.Abs(c.Value - value) < 0.0001;
        static void Validate(GpuTuningControl c, double value)
        {
            double steps = (value - c.Min) / c.Step;
            if (!c.IsSupported || !double.IsFinite(value) || value < c.Min || value > c.Max ||
                Math.Abs(steps - Math.Round(steps)) > 0.0001)
                throw new InvalidOperationException($"OverdriveN rejected unsupported or out-of-range value {value}.");
        }

        void Clock(int domain, GpuTuningControl control, double? requested)
        {
            if (reset && control.IsSupported)
            {
                var defaults = (int[])state.Clocks[domain].Clone();
                defaults[1] = 1; // ODNControlType_Default
                result.Add(new((Setting)domain, defaults, s => (domain == 0 ? s.CoreClock : s.MemoryClock).IsSupported));
                return;
            }
            if (requested is not double value || EqualsValue(control, value)) return;
            Validate(control, value);
            result.Add(new((Setting)domain, state.ClockChange(domain, value),
                s => EqualsValue(domain == 0 ? s.CoreClock : s.MemoryClock, value)));
        }
        Clock(0, before.CoreClock, request.CoreClock);
        Clock(1, before.MemoryClock, request.MemoryClock);

        var power = (int[])state.Power.Clone();
        void Update(int index, GpuTuningControl control, double? requested)
        {
            if (requested is not double value || EqualsValue(control, value)) return;
            Validate(control, value);
            power[index] = checked((int)value);
        }
        Update(1, before.PowerLimit, request.PowerLimit);
        Update(2, before.TemperatureTarget, request.TemperatureTarget);
        if (reset && (before.PowerLimit.IsSupported || before.TemperatureTarget.IsSupported) ||
            !power.SequenceEqual(state.Power))
        {
            power[0] = reset ? Auto : Manual;
            result.Add(new(Setting.Power, power, s =>
                (!before.PowerLimit.IsSupported || EqualsValue(s.PowerLimit, reset ? before.PowerLimit.DefaultValue : power[1])) &&
                (!before.TemperatureTarget.IsSupported || EqualsValue(s.TemperatureTarget, reset ? before.TemperatureTarget.DefaultValue : power[2]))));
        }

        var fan = (int[])state.Fan.Clone();
        if (request.FanMode == GpuFanMode.CustomCurve) throw new InvalidOperationException("ADL fan curves are unavailable.");
        if (request.FanMode == GpuFanMode.Manual)
        {
            double target = request.FanSpeed ?? throw new InvalidOperationException("Missing ADL fan target.");
            Validate(before.FanSpeed, target);
            if (before.CurrentFanMode != GpuFanMode.Manual || !EqualsValue(before.FanSpeed, target))
            {
                fan[0] = Manual;
                fan[4] = (int)target;
                result.Add(new(Setting.Fan, fan, s => s.CurrentFanMode == GpuFanMode.Manual && EqualsValue(s.FanSpeed, target)));
            }
        }
        else if ((reset || request.FanSpeed.HasValue) && before.CurrentFanMode == GpuFanMode.Manual)
        {
            fan[0] = Auto;
            result.Add(new(Setting.Fan, fan, s => s.FanAutomaticSupported && s.CurrentFanMode == GpuFanMode.Automatic));
        }
        return result;
    }
}
