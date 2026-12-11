using SynToolkit.Stores;
using SynToolkit.Utils;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace SynToolkit.Services.ConfigurationServices
{
    /// <summary>
    /// Clears the NoStartMenuMorePrograms policy that hides the All apps list in Start.
    /// Toggle on = All apps list available; off = hidden by policy.
    /// </summary>
    internal class StartMenuAllProgramsConfigurationService : IConfigurationService
    {
        private const string POLICY_KEY = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
        private const string VALUE = "NoStartMenuMorePrograms";
        private readonly ConfigurationStore _store;

        public StartMenuAllProgramsConfigurationService(
            [FromKeyedServices("StartMenuAllPrograms")] ConfigurationStore store)
        {
            _store = store;
        }

        public void Disable()
        {
            RegistryHelper.SetValue(POLICY_KEY, VALUE, 1, RegistryValueKind.DWord);
            _store.CurrentSetting = IsEnabled();
        }

        public void Enable()
        {
            RegistryHelper.DeleteValue(POLICY_KEY, VALUE);
            _store.CurrentSetting = IsEnabled();
        }

        public bool IsEnabled() => !RegistryHelper.IsMatch(POLICY_KEY, VALUE, 1);
    }
}
