#nullable enable

using Microsoft.Win32;

namespace SynToolkit.Utils
{
    /// <summary>
    /// Stores the seasonal winter look as an app preference next to the other
    /// SynToolkit settings, so it survives restarts and roaming profiles.
    /// </summary>
    public static class WinterThemeHelper
    {
        private const string SettingsKey = @"HKLM\SOFTWARE\SynToolkit";
        private const string ValueName = "WinterTheme";

        public static bool IsEnabled
        {
            get
            {
                try
                {
                    // Missing value means default on; only an explicit 0 turns it off.
                    if (!RegistryHelper.TryReadValue(SettingsKey, ValueName, out object? value) || value is null)
                    {
                        return true;
                    }

                    return !Equals(System.Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture), 0);
                }
                catch (System.Exception exception)
                {
                    App.logger?.Warn(exception, "Unable to read the winter theme preference.");
                    return true;
                }
            }
        }

        public static void SetEnabled(bool enabled)
        {
            RegistryHelper.SetValue(SettingsKey, ValueName, enabled ? 1 : 0, RegistryValueKind.DWord);
        }
    }
}
