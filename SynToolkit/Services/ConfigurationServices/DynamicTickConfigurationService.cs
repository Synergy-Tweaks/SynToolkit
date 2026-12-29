#nullable enable

using Microsoft.Extensions.DependencyInjection;
using SynToolkit.Services.Bcd;
using SynToolkit.Stores;

namespace SynToolkit.Services.ConfigurationServices
{
    /// <summary>
    /// SynergyOS sets the boot option disabledynamictick to yes.
    /// Toggle on = dynamic tick enabled (Windows default); off = disabled (SOS).
    /// Uses the BCD provider because bcdedit prints Yes and No in the Windows language.
    /// </summary>
    internal class DynamicTickConfigurationService : IConfigurationService
    {
        private readonly ConfigurationStore _store;
        private readonly IBcdService _bcdService;

        public DynamicTickConfigurationService(
            [FromKeyedServices("DynamicTick")] ConfigurationStore store,
            IBcdService bcdService)
        {
            _store = store;
            _bcdService = bcdService;
        }

        public void Disable()
        {
            _bcdService.SetBooleanElement(
                WellKnownObjectIdentifiers.Current,
                WellKnownElementTypes.DisableDynamicTick,
                true);
            _store.CurrentSetting = IsEnabled();
            App.ContentDialogCaller("restart");
        }

        public void Enable()
        {
            if (IsEnabled())
            {
                _store.CurrentSetting = true;
                return;
            }

            _bcdService.DeleteElement(
                WellKnownObjectIdentifiers.Current,
                WellKnownElementTypes.DisableDynamicTick);
            _store.CurrentSetting = IsEnabled();
            App.ContentDialogCaller("restart");
        }

        public bool IsEnabled() =>
            _bcdService.GetElementValue(
                WellKnownObjectIdentifiers.Current,
                WellKnownElementTypes.DisableDynamicTick) is not true;
    }
}
