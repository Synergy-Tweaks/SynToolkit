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
                    return RegistryHelper.IsMatch(SettingsKey, ValueName, 1);
                }
                catch (System.Exception exception)
                {
                    App.logger?.Warn(exception, "Unable to read the winter theme preference.");
                    return false;
                }
            }
        }

        public static void SetEnabled(bool enabled)
        {
            if (enabled)
            {
                RegistryHelper.SetValue(SettingsKey, ValueName, 1, RegistryValueKind.DWord);
            }
            else
            {
                RegistryHelper.DeleteValue(SettingsKey, ValueName);
            }
        }
    }
}
