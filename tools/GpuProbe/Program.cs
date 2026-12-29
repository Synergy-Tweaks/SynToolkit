using System.Diagnostics;
using SynToolkit.Services.GpuTuning;

if (args.Contains("--self-test"))
{
    AdlxTests.Run();
    NvidiaTests.Run();
    return;
}

using var amd = new AmdGpuTuningProvider();
var nvidia = new NvidiaGpuTuningProvider();
var dll = Path.Combine(Environment.SystemDirectory, Environment.Is64BitProcess ? "amdadlx64.dll" : "amdadlx32.dll");
var report = new List<string> { $"ADLX runtime: {(File.Exists(dll) ? FileVersionInfo.GetVersionInfo(dll).FileVersion : "missing")}" };
var nvDll = Path.Combine(Environment.SystemDirectory, Environment.Is64BitProcess ? "nvapi64.dll" : "nvapi.dll");
report.Add($"NVAPI runtime: {(File.Exists(nvDll) ? FileVersionInfo.GetVersionInfo(nvDll).FileVersion : "missing")}");
foreach (var provider in new IGpuTuningProvider[] { amd, nvidia })
{
    report.Add(provider.ProviderKey);
    var devices = await provider.DiscoverAsync();
    if (devices.Count == 0) report.Add((provider == amd ? amd.InitializationError : nvidia.InitializationError) ?? "No GPUs reported.");
    foreach (var device in devices)
    {
        var snapshot = await provider.ReadAsync(device.Id);
        report.Add($"{device.DisplayName} | {device.HardwareClass} | {device.SupportLevel} | {device.SupportReason}");
        foreach (var (name, control) in new[] { ("Core", snapshot.CoreClock), ("Memory", snapshot.MemoryClock),
            ("Power", snapshot.PowerLimit), ("Temperature target", snapshot.TemperatureTarget), ("Fan", snapshot.FanSpeed) })
        {
            report.Add(control.IsSupported
                ? $"{name}: {control.Value} {control.Unit}, range {control.Min}..{control.Max}, step {control.Step}"
                : $"{name}: {control.LockReason}");
        }
        report.Add($"Fan mode: {snapshot.CurrentFanMode}. {snapshot.FanCurveLockReason}");
        report.Add($"Live: {snapshot.Stats.CoreClock}, {snapshot.Stats.MemoryClock}, {snapshot.Stats.Temperature}, {snapshot.Stats.Power}, {snapshot.Stats.Fan}");
    }
}

var path = Path.Combine(AppContext.BaseDirectory, "GpuReport.txt");
Console.WriteLine(string.Join(Environment.NewLine, report));
File.WriteAllLines(path, report);
Console.WriteLine($"Saved {path}");

// The standalone diagnostic has no access to the provider's hardware write paths.
internal static class GpuTuningAdmin
{
    internal static bool IsAdministrator() => false;
    internal const string AdminRequiredMessage = "Read-only probe.";
}
