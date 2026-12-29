#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;
using SynToolkit.Utils;

namespace SynToolkit.Services.Network
{
    /// <summary>
    /// Per-adapter TCP values that stop Windows from delaying acknowledgements.
    /// Uses RegistryHelper, so the tweak history can undo every change.
    /// </summary>
    internal sealed class TcpAckSettings
    {
        public const string InterfacesKey =
            @"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";

        private const string AckFrequency = "TcpAckFrequency";
        private const string DelayedAckTicks = "TcpDelAckTicks";

        private readonly string _interfacesKey;

        public TcpAckSettings(string interfacesKey = InterfacesKey) => _interfacesKey = interfacesKey;

        /// <summary>Writes the values for the adapters Windows has TCP settings for. Returns how many.</summary>
        public int Apply(IEnumerable<string> adapterIds)
        {
            HashSet<string> wanted = new(adapterIds, StringComparer.OrdinalIgnoreCase);
            List<string> keys = GetInterfaceKeys().Where(item => wanted.Contains(item.Id)).Select(item => item.Key).ToList();
            foreach (string key in keys)
            {
                RegistryHelper.SetValue(key, AckFrequency, 1, RegistryValueKind.DWord);
                RegistryHelper.SetValue(key, DelayedAckTicks, 0, RegistryValueKind.DWord);
            }

            if (!keys.All(IsApplied))
            {
                throw new InvalidOperationException("Windows did not keep the TCP acknowledgement settings.");
            }

            return keys.Count;
        }

        /// <summary>Removes the values from every adapter, which is the Windows default.</summary>
        public void Remove()
        {
            foreach ((_, string key) in GetInterfaceKeys())
            {
                foreach (string name in new[] { AckFrequency, DelayedAckTicks })
                {
                    if (RegistryHelper.GetValue(key, name) is not null)
                    {
                        RegistryHelper.DeleteValue(key, name);
                    }
                }
            }
        }

        /// <summary>
        /// True when any adapter has the values. Adapters added later (VPN, USB, virtual) do not
        /// have them, so requiring all of them would show the tweak as off.
        /// </summary>
        public bool IsAppliedToAnyAdapter() => GetInterfaceKeys().Any(item => IsApplied(item.Key));

        private static bool IsApplied(string key) =>
            RegistryHelper.IsMatch(key, AckFrequency, 1) && RegistryHelper.IsMatch(key, DelayedAckTicks, 0);

        private List<(string Id, string Key)> GetInterfaceKeys()
        {
            RegistryHelper.GetNames(_interfacesKey, out _, out string[] ids);
            return ids.Select(id => (id, $@"{_interfacesKey}\{id}")).ToList();
        }
    }
}
