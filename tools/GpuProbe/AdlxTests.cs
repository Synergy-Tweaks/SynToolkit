using System.Runtime.InteropServices;
using SynToolkit.Models.GpuTuning;
using SynToolkit.Services.GpuTuning;
using SynToolkit.Services.GpuTuning.Adlx;
using static SynToolkit.Services.GpuTuning.Adlx.AdlxNative;

internal sealed class AdlxTests : IDisposable
{
    private readonly List<Delegate> callbacks = [];
    private readonly List<IntPtr> allocations = [];

    private IntPtr Interface(params (int Slot, Delegate Method)[] methods)
    {
        var obj = Marshal.AllocHGlobal(IntPtr.Size);
        var table = Marshal.AllocHGlobal(24 * IntPtr.Size);
        allocations.AddRange([obj, table]);
        Marshal.WriteIntPtr(obj, table);
        foreach (var (slot, method) in methods)
        {
            callbacks.Add(method);
            Marshal.WriteIntPtr(table, slot * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(method));
        }
        return obj;
    }

    public void Dispose()
    {
        foreach (var ptr in allocations) Marshal.FreeHGlobal(ptr);
        GC.KeepAlive(callbacks);
    }

    public static void Run()
    {
        var root = Path.Combine(Environment.SystemDirectory, @"DriverStore\FileRepository");
        Check(AdlxSession.DriverDirectory(Path.Combine(root, @"amd.inf_123\B123\driver.dll")) != null);
        Check(AdlxSession.DriverDirectory(Path.Combine(root, @"..\other\driver.dll")) == null);
        Check(AdlxSession.DriverDirectory("driver.dll") == null);
        using var test = new AdlxTests();
        foreach (string kind in new[] { "Graphics", "VRAM", "Fan" }) test.CheckStates(kind);
        test.CheckPower();
        Console.WriteLine("ADLX simulation passed.");
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Unexpected ADLX simulation result.");
    }

    private void CheckStates(string kind)
    {
        int first = kind == "VRAM" ? 7 : 3;
        int releases = 0, staged = 75, commits = 0, invalid = -1;
        ReleaseFn release = _ => ++releases;
        var lower = Interface((1, release), (3, new GetIntFn((IntPtr _, out int v) => { v = 51; return 0; })));
        var last = Interface((1, release), (3, new GetIntFn((IntPtr _, out int v) => { v = 75; return 0; })),
            (4, new SetIntFn((_, v) => { staged = v; return 0; })));
        var list = Interface((1, release), (3, new ListSizeFn(_ => 2)),
            (11, new StateListAtFn((IntPtr _, uint i, out IntPtr ptr) => { ptr = i == 1 ? last : lower; return 0; })));
        var source = Interface(
            (first, new GetRangesFn((IntPtr _, out AdlxIntRange range, out AdlxIntRange other) =>
                { range = new() { MinValue = 10, MaxValue = 100, Step = 5 }; other = default; return 0; })),
            (first + 1, new GetStatesFn((IntPtr _, out IntPtr items) => { items = list; return 0; })),
            (first + 3, new ValidateStatesFn((IntPtr _, IntPtr items, out int index) => { index = invalid; return 0; })),
            (first + 4, new SetStatesFn((_, items) => { commits++; return items == list ? 0 : 3; })));

        GpuTuningControl Access(int? value) => AmdGpuTuningProvider.AccessLastState(source, first, kind, value);
        Check(Access(null) is { Min: 55, Value: 75 } && commits == 0);
        Check(!Access(52).IsSupported && !Access(76).IsSupported && commits == 0);
        Check(Access(80).IsSupported && staged == 80 && commits == 1);
        invalid = 1;
        Check(!Access(85).IsSupported && commits == 1 && releases == 15);
    }

    private void CheckPower()
    {
        int current = 0, writes = 0;
        bool ignore = false;
        var power = Interface((1, new ReleaseFn(_ => 0)),
            (2, new QueryInterfaceFn((IntPtr self, string iid, out IntPtr ptr) =>
                { ptr = iid == "IADLXManualPowerTuning" ? self : IntPtr.Zero; return ptr == IntPtr.Zero ? 6 : 0; })),
            (3, new GetRangeFn((IntPtr _, out AdlxIntRange r) =>
                { r = new() { MinValue = -10, MaxValue = 10, Step = 1 }; return 0; })),
            (4, new GetIntFn((IntPtr _, out int v) => { v = current; return 0; })),
            (5, new SetIntFn((_, v) => { writes++; if (!ignore) current = v; return 0; })));
        var tuning = Interface(
            (11, new TuningIsSupportedFn((IntPtr _, IntPtr gpu, out byte flag) => { flag = 1; return 0; })),
            (17, new TuningGetInterfaceFn((IntPtr _, IntPtr gpu, out IntPtr ptr) => { ptr = power; return 0; })));
        bool Apply(double value)
        {
            List<string> errors = [];
            AmdGpuTuningProvider.ApplyManual(tuning, IntPtr.Zero, new() { PowerLimit = value }, errors);
            return errors.Count == 0;
        }
        Check(Apply(0) && !Apply(11) && !Apply(double.NaN) && writes == 0);
        Check(Apply(-1) && current == -1 && writes == 1);
        ignore = true;
        Check(!Apply(-2) && writes == 2);
    }
}
