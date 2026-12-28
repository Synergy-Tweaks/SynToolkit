#nullable enable

using SynToolkit.Services.TweakJournal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using SynToolkit.Stores;
using SynToolkit.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceProcess;

namespace SynToolkit.Services.ConfigurationServices
{
    /// <summary>
    /// Printing services toggle matching SynergyOS Disable Print / Enable Print scripts.
    /// </summary>
    public sealed class PrintingConfigurationService : IConfigurationService
    {
        private const string SynToolkitStoreKey = @"HKLM\SOFTWARE\SynToolkit\Services\Printing";
        private const string ServicesRegistryPath = @"SYSTEM\CurrentControlSet\Services";

        // SynergyOS 2. Configuration\Print\*.bat
        private static readonly string[] ServiceNames =
        {
            "Spooler",
            "PrintNotify",
            "Fax",
            "PrintWorkflowUserSvc"
        };

        private readonly ConfigurationStore _configurationStore;

        public PrintingConfigurationService(
            [FromKeyedServices("Printing")] ConfigurationStore configurationStore)
        {
            _configurationStore = configurationStore;
        }

        public void Disable()
        {
            IReadOnlyList<string> installedServices = GetInstalledServices();
            EnsureAnyServiceIsInstalled(installedServices);

            // Snapshots left behind by an interrupted Enable would restore a stale start type.
            if (IsEnabled())
            {
                foreach (string serviceName in installedServices)
                {
                    ClearSnapshot(serviceName);
                }
            }

            foreach (string serviceName in installedServices)
            {
                CaptureOriginalState(serviceName);
            }

            foreach (string serviceName in installedServices)
            {
                SetStartupType(serviceName, ServiceStartMode.Disabled);
                TryRunServiceAction(() => ServiceHelper.StopService(serviceName, TimeSpan.FromSeconds(15)));
            }

            _configurationStore.CurrentSetting = IsEnabled();
        }

        public void Enable()
        {
            IReadOnlyList<string> installedServices = GetInstalledServices();
            EnsureAnyServiceIsInstalled(installedServices);

            Dictionary<string, ServiceSnapshot> restoreStates = installedServices.ToDictionary(
                serviceName => serviceName,
                ReadSnapshotOrDefault,
                StringComparer.OrdinalIgnoreCase);

            foreach ((string serviceName, ServiceSnapshot snapshot) in restoreStates)
            {
                SetStartupType(serviceName, snapshot.StartMode);
                if (snapshot.StartMode == ServiceStartMode.Automatic)
                {
                    TryRunServiceAction(() => ServiceHelper.SetDelayedAutoStart(serviceName, snapshot.DelayedAutoStart));
                }

                if (snapshot.WasRunning && snapshot.StartMode != ServiceStartMode.Disabled)
                {
                    TryRunServiceAction(() => ServiceHelper.StartService(serviceName, TimeSpan.FromSeconds(15)));
                }
            }

            foreach (string serviceName in installedServices)
            {
                ClearSnapshot(serviceName);
            }

            _configurationStore.CurrentSetting = IsEnabled();
        }

        public bool IsEnabled()
        {
            IReadOnlyList<string> installedServices = GetInstalledServices();
            EnsureAnyServiceIsInstalled(installedServices);
            return installedServices.All(serviceName =>
                TryGetStartupType(serviceName, out ServiceStartMode startMode) &&
                startMode != ServiceStartMode.Disabled);
        }

        // Per-user services ("<name>_<suffix>") cannot be opened through the service control manager,
        // so fall back to the registry value the SCM reads the next time the service starts.
        private static void SetStartupType(string serviceName, ServiceStartMode startMode)
        {
            try
            {
                ServiceHelper.SetStartupType(serviceName, startMode);
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                // Undo goes through the service control manager, which has just refused this service.
                TweakChangeScope.MarkUnjournaled($"protected service: {serviceName}");
                using RegistryKey? serviceKey = Registry.LocalMachine.OpenSubKey(
                    $@"{ServicesRegistryPath}\{serviceName}",
                    writable: true);
                serviceKey?.SetValue("Start", ToRegistryStart(startMode), RegistryValueKind.DWord);
            }
        }

        private static bool TryGetStartupType(string serviceName, out ServiceStartMode startMode)
        {
            if (ServiceHelper.TryGetStartupType(serviceName, out startMode))
            {
                return true;
            }

            using RegistryKey? serviceKey = Registry.LocalMachine.OpenSubKey($@"{ServicesRegistryPath}\{serviceName}");
            if (serviceKey?.GetValue("Start") is int startValue)
            {
                startMode = startValue switch
                {
                    0 => ServiceStartMode.Boot,
                    1 => ServiceStartMode.System,
                    2 => ServiceStartMode.Automatic,
                    4 => ServiceStartMode.Disabled,
                    _ => ServiceStartMode.Manual
                };
                return true;
            }

            return false;
        }

        private static int ToRegistryStart(ServiceStartMode startMode) => startMode switch
        {
            ServiceStartMode.Boot => 0,
            ServiceStartMode.System => 1,
            ServiceStartMode.Automatic => 2,
            ServiceStartMode.Disabled => 4,
            _ => 3
        };

        private static bool TryGetDelayedAutoStart(string serviceName)
        {
            try
            {
                return ServiceHelper.GetDelayedAutoStart(serviceName);
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                // Per-user services are not in the SCM; they do not support delayed auto-start.
                return false;
            }
        }

        private static void TryRunServiceAction(Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or System.TimeoutException)
            {
                // Per-user services reject start/stop requests; the start type still applies at next boot.
            }
        }

        private static IReadOnlyList<string> GetInstalledServices() =>
            ServiceNames
                .SelectMany(ResolveInstalledNames)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        // Per-user services register as "<name>_<suffix>" and the suffix differs on every machine,
        // so prefer those instances over the bare template name.
        private static IEnumerable<string> ResolveInstalledNames(string serviceName)
        {
            using RegistryKey? servicesKey = Registry.LocalMachine.OpenSubKey(ServicesRegistryPath);
            if (servicesKey is not null)
            {
                string prefix = serviceName + "_";
                string[] perUserNames = servicesKey.GetSubKeyNames()
                    .Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (perUserNames.Length > 0)
                {
                    return perUserNames;
                }
            }

            return ServiceHelper.ServiceExists(serviceName) ? new[] { serviceName } : Array.Empty<string>();
        }

        private static void EnsureAnyServiceIsInstalled(IReadOnlyCollection<string> installedServices)
        {
            if (installedServices.Count == 0)
            {
                throw new InvalidOperationException(
                    "No supported Windows printing services are installed on this computer.");
            }
        }

        private static void CaptureOriginalState(string serviceName)
        {
            if (HasSnapshot(serviceName))
            {
                return;
            }

            if (!TryGetStartupType(serviceName, out ServiceStartMode startMode))
            {
                throw new InvalidOperationException(
                    $"Could not read the startup type for printing service '{serviceName}'. No services were disabled.");
            }

            bool delayedAutoStart = startMode == ServiceStartMode.Automatic && TryGetDelayedAutoStart(serviceName);
            bool wasRunning = ServiceHelper.TryGetStatus(serviceName, out ServiceControllerStatus status) &&
                status == ServiceControllerStatus.Running;

            RegistryHelper.SetValue(
                SynToolkitStoreKey,
                SnapshotStartModeValue(serviceName),
                (int)startMode,
                RegistryValueKind.DWord);
            RegistryHelper.SetValue(
                SynToolkitStoreKey,
                SnapshotWasRunningValue(serviceName),
                wasRunning ? 1 : 0,
                RegistryValueKind.DWord);
            RegistryHelper.SetValue(
                SynToolkitStoreKey,
                SnapshotDelayedAutoStartValue(serviceName),
                delayedAutoStart ? 1 : 0,
                RegistryValueKind.DWord);
            RegistryHelper.SetValue(
                SynToolkitStoreKey,
                SnapshotPresentValue(serviceName),
                1,
                RegistryValueKind.DWord);
        }

        private static ServiceSnapshot ReadSnapshotOrDefault(string serviceName)
        {
            if (!HasSnapshot(serviceName))
            {
                // SynergyOS Enable Print sets Start=2 (Automatic).
                return new ServiceSnapshot(ServiceStartMode.Automatic, false, false);
            }

            object? storedMode = RegistryHelper.GetValue(
                SynToolkitStoreKey,
                SnapshotStartModeValue(serviceName));
            if (storedMode is not int modeValue || !Enum.IsDefined(typeof(ServiceStartMode), modeValue))
            {
                throw new InvalidOperationException(
                    $"The saved state for printing service '{serviceName}' is invalid. No services were restored.");
            }

            return new ServiceSnapshot(
                (ServiceStartMode)modeValue,
                RegistryHelper.IsMatch(
                    SynToolkitStoreKey,
                    SnapshotWasRunningValue(serviceName),
                    1),
                (ServiceStartMode)modeValue == ServiceStartMode.Automatic &&
                    RegistryHelper.IsMatch(
                        SynToolkitStoreKey,
                        SnapshotDelayedAutoStartValue(serviceName),
                        1));
        }

        private static bool HasSnapshot(string serviceName) =>
            RegistryHelper.IsMatch(
                SynToolkitStoreKey,
                SnapshotPresentValue(serviceName),
                1);

        private static void ClearSnapshot(string serviceName)
        {
            RegistryHelper.DeleteValue(SynToolkitStoreKey, SnapshotPresentValue(serviceName));
            RegistryHelper.DeleteValue(SynToolkitStoreKey, SnapshotStartModeValue(serviceName));
            RegistryHelper.DeleteValue(SynToolkitStoreKey, SnapshotWasRunningValue(serviceName));
            RegistryHelper.DeleteValue(SynToolkitStoreKey, SnapshotDelayedAutoStartValue(serviceName));
        }

        private static string SnapshotPresentValue(string serviceName) => $"{serviceName}_SnapshotPresent";
        private static string SnapshotStartModeValue(string serviceName) => $"{serviceName}_StartMode";
        private static string SnapshotWasRunningValue(string serviceName) => $"{serviceName}_WasRunning";
        private static string SnapshotDelayedAutoStartValue(string serviceName) => $"{serviceName}_DelayedAutoStart";

        private sealed record ServiceSnapshot(
            ServiceStartMode StartMode,
            bool WasRunning,
            bool DelayedAutoStart);
    }
}

