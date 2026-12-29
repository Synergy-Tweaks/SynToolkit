using NvAPIWrapper.Native.GPU;
using NvAPIWrapper.Native.GPU.Structures;
using SynToolkit.Models.GpuTuning;
using static SynToolkit.Services.GpuTuning.NvidiaGpuTuningProvider;

internal static class NvidiaTests
{
    internal static void Run()
    {
        static void Check(bool condition)
        {
            if (!condition) throw new InvalidOperationException("Unexpected NVAPI data.");
        }

        var state = PerformanceStateId.P0_3DPerformance;
        var changes = ClockChanges(-15, 75);
        var clocks = changes.Clocks[state];
        Check(clocks.Length == 2 && changes.Voltages[state].Length == 0);
        Check(clocks[0].DomainId == PublicClockDomain.Graphics && clocks[0].FrequencyDeltaInkHz.DeltaValue == -15000);
        Check(clocks[1].DomainId == PublicClockDomain.Memory && clocks[1].FrequencyDeltaInkHz.DeltaValue == 75000);
        Check(ClockChanges(null, -10).Clocks[state].Single().DomainId == PublicClockDomain.Memory);

        var range = Limit(70, 110, 100, 100, "%");
        Check(Accepts(range, 70) && Accepts(range, 110) && !Accepts(range, 111) && !Accepts(range, double.NaN));
        Check(!Limit(0, 0, 0, 0, "%").IsSupported);
        PrivatePowerPoliciesStatusV1.PowerPolicyStatusEntry[] policies = [new(100000), new(50000)];
        SetPowerTarget(policies, 92.5);
        Check(policies[0].PowerTargetInPCM == 92500 && policies[1].PowerTargetInPCM == 50000);

        var original = new PrivateFanCoolersControlV1(
            [new(2, FanCoolersControlMode.Auto), new(7, FanCoolersControlMode.Auto)], 12);
        var manual = FanChanges(original, GpuFanMode.Manual, 55);
        Check(manual.UnknownUInt == 12 && manual.FanCoolersControlEntries.Select(c => c.CoolerId).SequenceEqual(new uint[] { 2, 7 }));
        Check(manual.FanCoolersControlEntries.All(c => c.Level == 55 && c.ControlMode == FanCoolersControlMode.Manual));
        Check(FanChanges(manual, GpuFanMode.Automatic, 55).FanCoolersControlEntries.All(c => c.ControlMode == FanCoolersControlMode.Auto));
        Console.WriteLine("NVAPI data checks passed.");
    }
}
