#nullable enable

using System.Security.Principal;

namespace SynToolkit.Services.GpuTuning;

internal static class GpuTuningAdmin
{
    internal static string AdminRequiredMessage =>
        App.GetValueFromItemList("GpuTuner_AdminRequired");

    internal static bool IsAdministrator()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}
