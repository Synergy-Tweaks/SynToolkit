#nullable enable

using System;
using Microsoft.Extensions.DependencyInjection;

namespace SynToolkit.Services.GpuTuning;

public static class GpuTunerStartup
{
    public static void RestorePendingOrApplyKeptProfile()
    {
        try
        {
            GpuTuningSession session = App._host.Services.GetRequiredService<GpuTuningSession>();
            session.RestorePendingOnLaunchAsync().GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, "[GPU Tuner] Startup restore/apply failed.");
        }
    }
}
