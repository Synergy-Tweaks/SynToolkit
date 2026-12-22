#nullable enable

using SynToolkit.Services.TweakJournal;
using System;
using System.ServiceProcess;

namespace SynToolkit.Utils
{
    /// <summary>Restores journaled service states through ServiceHelper.</summary>
    internal sealed class ServiceRestorer : IServiceRestorer
    {
        private static readonly TimeSpan RunStateTimeout = TimeSpan.FromSeconds(15);

        public void RestoreConfiguration(string serviceName, ServiceState state)
        {
            if (!ServiceHelper.TryGetStartupType(serviceName, out ServiceStartMode current))
            {
                App.logger.Warn($"[TWEAKJOURNAL] Service {serviceName} no longer exists, so there is nothing to restore.");
                return;
            }

            ServiceStartMode original = (ServiceStartMode)state.StartType;
            if (current != original)
            {
                ServiceHelper.SetStartupType(serviceName, original);
            }

            if (original == ServiceStartMode.Automatic
                && ServiceHelper.GetDelayedAutoStart(serviceName) != state.DelayedAutoStart)
            {
                ServiceHelper.SetDelayedAutoStart(serviceName, state.DelayedAutoStart);
            }
        }

        // The startup type is already restored, so a service that refuses now is corrected by the next restart.
        public void RestoreRunState(string serviceName, ServiceState state)
        {
            if (!ServiceHelper.ServiceExists(serviceName))
            {
                return;
            }

            try
            {
                if (!state.WasRunning)
                {
                    ServiceHelper.StopService(serviceName, RunStateTimeout);
                }
                else if (state.StartType != (int)ServiceStartMode.Disabled)
                {
                    ServiceHelper.StartService(serviceName, RunStateTimeout);
                }
            }
            catch (Exception exception)
            {
                App.logger.Warn(exception, $"[TWEAKJOURNAL] Service {serviceName} needs a restart to return to its previous state.");
            }
        }
    }
}
