#nullable enable

using SynToolkit.Models.GpuTuning;

namespace SynToolkit.Services.GpuTuning;

internal static class GpuTuningCapabilityPolicy
{
    public const string IntegratedLockReason =
        "GPU Tuner can only change settings on discrete AMD or NVIDIA GPUs. Integrated GPUs stay in monitoring-only mode.";

    public const string IntelLockReason =
        "GPU Tuner does not support Intel GPUs. Tuning is limited to discrete AMD and NVIDIA GPUs.";

    public const string NotConfirmedDiscreteLockReason =
        "GPU Tuner could not confirm this GPU is a discrete AMD or NVIDIA GPU, so tuning writes are locked.";

    public const string UnsupportedVendorLockReason =
        "This GPU vendor has no tuning API in SynToolkit.";

    public static bool CanWrite(GpuTuningDevice device) => device.CanWrite;

    public static bool IsDiscreteAmdOrNvidia(GpuTuningDevice device) => device.IsDiscreteAmdOrNvidia;

    public static string LockReasonFor(GpuHardwareClass hardwareClass, string vendor)
    {
        if (vendor.Equals("Intel", StringComparison.OrdinalIgnoreCase))
        {
            return IntelLockReason;
        }

        return hardwareClass == GpuHardwareClass.Integrated
            ? IntegratedLockReason
            : NotConfirmedDiscreteLockReason;
    }
}
