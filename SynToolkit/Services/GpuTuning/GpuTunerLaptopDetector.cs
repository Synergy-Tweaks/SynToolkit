#nullable enable

using System;
using System.Globalization;
using System.Linq;
using System.Management;

namespace SynToolkit.Services.GpuTuning;

public static class GpuTunerLaptopDetector
{
    public static bool IsLaptop()
    {
        try
        {
            using var computerSearcher = new ManagementObjectSearcher("SELECT PCSystemType FROM Win32_ComputerSystem");
            foreach (ManagementObject computer in computerSearcher.Get())
            {
                if (Convert.ToInt32(computer["PCSystemType"], CultureInfo.InvariantCulture) is 2 or 8)
                {
                    return true;
                }
            }

            using var enclosureSearcher = new ManagementObjectSearcher("SELECT ChassisTypes FROM Win32_SystemEnclosure");
            foreach (ManagementObject enclosure in enclosureSearcher.Get())
            {
                if (enclosure["ChassisTypes"] is ushort[] chassisTypes &&
                    chassisTypes.Any(type => type is 8 or 9 or 10 or 11 or 12 or 14 or 18 or 21 or 30 or 31 or 32))
                {
                    return true;
                }
            }

            using var batterySearcher = new ManagementObjectSearcher("SELECT DeviceID FROM Win32_Battery");
            foreach (ManagementObject _ in batterySearcher.Get())
            {
                return true;
            }
        }
        catch (Exception exception)
        {
            App.logger.Debug(exception, "[GPU Tuner] Laptop detection failed.");
        }

        return false;
    }
}
