# SynToolkit AMD and NVIDIA test build

Extract the entire ZIP to a writable folder on Windows x64. Run GpuProbe.exe first. It reads the installed ADLX, ADL and NVAPI runtimes and each adapter through the same provider as SynToolkit. It writes GpuReport.txt beside the probe without changing GPU settings. Include that report, the GPU driver version and any SynToolkit error message with feedback.

For a live check, close MSI Afterburner and other utilities that automatically apply GPU settings. Launch SynToolkit/SynToolkit.exe as administrator and open GPU Tuner. Select the discrete Radeon or NVIDIA GPU. Compare the reported limits with the probe. Live clocks vary with workload.

If the power limit allows lowering it, record the original setting and lower it by one driver step. Apply, then let the 15-second timer expire. Check that the original limit returns in both the app and a fresh probe run. Avoid changing voltage or increasing clocks for this check.

For modern AMD drivers, ADLX decides which controls are available. Curve-only cards expose the hottest point in percent. Cards with a target RPM use that control instead. Automatic restores the driver default target RPM. Temperature target is unavailable through this interface.

For older AMD drivers, the Windows x64 tuner tries the system ADL library when ADLX cannot provide tuning. The probe reports both APIs independently. Look for the adl section and include the Overdrive version, supported/enabled status and ranges in feedback. Only OverdriveN version 7 with X2 capabilities and a confirmed discrete adapter can enable writes. The driver must report editable highest clock states. Power, temperature and fan targets depend on individual capabilities. No voltage or custom fan curve editing is provided. ADL profiles have separate identifiers from ADLX profiles.

For NVIDIA, clocks are P0 offsets in MHz, power is a percentage, and fan speed applies to all adjustable fans together. Separate fan settings and custom curves are unavailable. The probe shows the configured values separately from live measurements. A missing driver for the other vendor is expected.

## Developer checks

Run `dotnet run --project tools/GpuProbe -c Release -- --self-test` to test the state list and power write paths against simulated ADLX interfaces and check ADL OverdriveN and NVAPI request structures without hardware. Omit `--self-test` for the read-only hardware report.
