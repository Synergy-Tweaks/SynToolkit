using SynToolkit.Models.GpuTuning;
using static SynToolkit.Services.GpuTuning.AdlGpuTuningProvider;

internal static class AdlTests
{
    internal static void Run()
    {
        static void Check(bool value)
        {
            if (!value) throw new InvalidOperationException("Unexpected OverdriveN data.");
        }

        var state = new State();
        state.Caps[1] = 1;
        state.Caps[3] = 50000;
        state.Caps[4] = 120000;
        state.Caps[5] = 100;
        state.Clocks[0] = [44, 0, 2, 80000, 850, 1, 1, 100000, 975, 1, 1];
        state.Power[2] = 90;
        state.Fan[5] = 75;
        var before = new GpuTuningSnapshot
        {
            CoreClock = state.Clock(0),
            PowerLimit = new() { IsSupported = true, Min = -10, Max = 10, Value = 0 },
            FanSpeed = new() { IsSupported = true, Min = 20, Max = 100, Value = 50 },
        };
        Check(before.CoreClock is { IsSupported: true, Min: 800, Value: 1000, Step: 1 });
        Check(Prepare(state, before, new() { CoreClock = 1000, PowerLimit = 0 }).Count == 0);
        var writes = Prepare(state, before, new() { CoreClock = 999, PowerLimit = -1,
            FanMode = GpuFanMode.Manual, FanSpeed = 55 });
        Check(writes.Count == 3 && !writes[0].Matches(before));
        Check(writes[0].Data.SequenceEqual(new[] { 44, 3, 2, 80000, 850, 1, 1, 99900, 975, 1, 1 }));
        Check(writes[1].Data.SequenceEqual(new[] { 3, -1, 90 }));
        Check(writes[2].Data[4] == 55 && writes[2].Data[5] == 75);
        Check(state.Clocks[0][7] == 100000 && state.Power[1] == 0);
        foreach (double bad in new[] { double.NaN, 700, 999.5, 1201 })
        {
            try { Prepare(state, before, new() { CoreClock = bad }); }
            catch (InvalidOperationException) { continue; }
            throw new InvalidOperationException("Invalid clock was accepted.");
        }
        state.Clocks[0][10] = 0;
        Check(!state.Clock(0).IsSupported);
        state.Clocks[0][2] = 90;
        Check(!state.Clock(0).IsSupported);
        Console.WriteLine("ADL OverdriveN data checks passed.");
    }
}
