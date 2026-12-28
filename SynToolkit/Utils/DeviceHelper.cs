using System.Management;

namespace SynToolkit.Utils
{
    public class DeviceHelper
    {
        public static bool? GetDeviceStatus(string deviceName)
        {
            using ManagementObjectSearcher searcher = CreateManagementSearcher(deviceName);
            using ManagementObjectCollection devices = searcher.Get();

            if (devices.Count is 0)
            {
                return null;
            }

            foreach (ManagementObject device in devices)
            {
                if (device["Status"] is not "OK")
                {
                    return false;
                }
            }

            return true;
        }

        public static void DisableDevice(string deviceName)
        {
            using ManagementObjectSearcher searcher = CreateManagementSearcher(deviceName);
            using ManagementObjectCollection devices = searcher.Get();

            foreach (ManagementObject device in devices)
            {
                if (device["Status"] is "OK")
                {
                    InvokeDeviceMethod(device, "Disable", deviceName);
                }
            }
        }

        public static void EnableDevice(string deviceName)
        {
            using ManagementObjectSearcher searcher = CreateManagementSearcher(deviceName);
            using ManagementObjectCollection devices = searcher.Get();

            foreach (ManagementObject device in devices)
            {
                if (device["Status"] is not "OK")
                {
                    InvokeDeviceMethod(device, "Enable", deviceName);
                }
            }
        }

        private static void InvokeDeviceMethod(ManagementObject device, string methodName, string deviceName)
        {
            using ManagementBaseObject result = device.InvokeMethod(methodName, new ManagementObject(), new InvokeMethodOptions());
            object returnValue = result?["ReturnValue"];
            if (returnValue is null || Convert.ToInt32(returnValue) != 0)
            {
                throw new InvalidOperationException(
                    $"Failed to {methodName.ToLowerInvariant()} device '{deviceName}' (WMI return value: {returnValue ?? "none"}).");
            }
        }

        private static ManagementObjectSearcher CreateManagementSearcher(string deviceName)
        {
            // https://stackoverflow.com/a/75797439
            ManagementNamedValueCollection context = new();
            context.Add("MI_OPERATIONOPTIONS_POWERSHELL_CMDLETNAME", "XXX-PnpDevice");

            EnumerationOptions options = new()
            {
                Context = context
            };

            string escapedDeviceName = deviceName.Replace("\\", "\\\\").Replace("'", "\\'");
            return new("root\\CIMV2", $"SELECT * FROM Win32_PnPEntity WHERE Name LIKE '{escapedDeviceName}'", options);
        }
    }
}
