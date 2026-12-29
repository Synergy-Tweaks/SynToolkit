#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using Microsoft.Extensions.DependencyInjection;
using SynToolkit.Services.Network;
using SynToolkit.Stores;
using SynToolkit.Utils;

namespace SynToolkit.Services.ConfigurationServices
{
    /// <summary>
    /// SynergyOS disables Nagle (TcpAckFrequency=1, TcpDelAckTicks=0) on adapters
    /// and turns off TCP timestamps.
    /// Toggle on = optimizations applied.
    /// </summary>
    internal class NetworkLatencyConfigurationService : IConfigurationService
    {
        private readonly ConfigurationStore _store;
        private readonly TcpAckSettings _tcpAckSettings = new();

        public NetworkLatencyConfigurationService(
            [FromKeyedServices("NetworkLatency")] ConfigurationStore store)
        {
            _store = store;
        }

        public void Disable()
        {
            _tcpAckSettings.Remove();
            CommandPromptHelper.RunCommand("netsh int tcp set global timestamps=default");
            _store.CurrentSetting = IsEnabled();
        }

        public void Enable()
        {
            if (_tcpAckSettings.Apply(GetAdapterIds()) == 0)
            {
                throw new InvalidOperationException("No network adapter with TCP settings was found.");
            }

            CommandPromptHelper.RunCommand("netsh int tcp set global timestamps=disabled");
            _store.CurrentSetting = IsEnabled();
        }

        // Reads the adapters themselves, so changes made by the SynergyOS playbook show too.
        public bool IsEnabled() => _tcpAckSettings.IsAppliedToAnyAdapter();

        private static List<string> GetAdapterIds()
        {
            using ManagementObjectSearcher searcher = new("SELECT GUID FROM Win32_NetworkAdapter WHERE GUID IS NOT NULL");
            using ManagementObjectCollection adapters = searcher.Get();
            return adapters.Cast<ManagementBaseObject>()
                .Select(adapter => adapter["GUID"] as string)
                .OfType<string>()
                .ToList();
        }
    }
}
