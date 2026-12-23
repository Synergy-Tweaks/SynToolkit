#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SynToolkit.Services.Drivers
{
    internal enum DeviceDriverState
    {
        Ok,
        Missing,
        Problem,
    }

    internal enum DeviceKind
    {
        Unknown,
        Graphics,
        Ethernet,
        WiFi,
        Bluetooth,
        Audio,
        Camera,
        Storage,
        Usb,
        SerialIo,
        Chipset,
    }

    internal sealed record PnpDevice(
        string Name,
        string InstanceId,
        string PnpClass,
        IReadOnlyList<string> HardwareIds,
        IReadOnlyList<string> CompatibleIds,
        uint ErrorCode);

    internal sealed record SupportSite(string Name, string Url);

    /// <summary>
    /// Decides from Device Manager data whether a device lacks a driver, and what it is. Kept free
    /// of Windows and app dependencies so it can be tested without the hardware.
    /// </summary>
    internal static class DeviceDriverStatus
    {
        // Software, paired, and virtual devices: the user has no driver to install for these.
        private static readonly string[] VirtualBuses =
        [
            "ROOT", "SWD", "SW", "HTREE", "STORAGE", "BTH", "BTHENUM", "BTHLE", "BTHLEDEVICE", "BTHHFENUM",
        ];

        private static readonly Dictionary<string, string> ChipVendors = new(StringComparer.OrdinalIgnoreCase)
        {
            ["8086"] = "Intel",
            ["8087"] = "Intel",
            ["1022"] = "AMD",
            ["1002"] = "AMD",
            ["10DE"] = "NVIDIA",
            ["0955"] = "NVIDIA",
            ["10EC"] = "Realtek",
            ["0BDA"] = "Realtek",
            ["14C3"] = "MediaTek",
            ["0E8D"] = "MediaTek",
            ["14E4"] = "Broadcom",
            ["0A5C"] = "Broadcom",
            ["168C"] = "Qualcomm",
            ["17CB"] = "Qualcomm",
            ["0CF3"] = "Qualcomm",
            ["1969"] = "Qualcomm",
            ["1B21"] = "ASMedia",
            ["174C"] = "ASMedia",
            ["11AB"] = "Marvell",
            ["1B4B"] = "Marvell",
            ["1D6A"] = "Marvell",
        };

        private static readonly (string Match, SupportSite Site)[] ComputerMakers =
        [
            ("ASUS", new("ASUS", "https://www.asus.com/support/")),
            ("Dell", new("Dell", "https://www.dell.com/support/home")),
            ("Alienware", new("Dell", "https://www.dell.com/support/home")),
            ("Hewlett", new("HP", "https://support.hp.com/drivers")),
            ("HP", new("HP", "https://support.hp.com/drivers")),
            ("Lenovo", new("Lenovo", "https://support.lenovo.com")),
            ("Micro-Star", new("MSI", "https://www.msi.com/support")),
            ("MSI", new("MSI", "https://www.msi.com/support")),
            ("Gigabyte", new("Gigabyte", "https://www.gigabyte.com/Support")),
            ("ASRock", new("ASRock", "https://www.asrock.com/support/index.asp")),
        ];

        public static DeviceDriverState GetState(string instanceId, uint errorCode)
        {
            string bus = instanceId.Split('\\')[0];
            if (VirtualBuses.Contains(bus, StringComparer.OrdinalIgnoreCase))
            {
                return DeviceDriverState.Ok;
            }

            return errorCode switch
            {
                // 22: disabled by the user. 32: its service is disabled. 45: not connected.
                // 47: ready to be unplugged. All are deliberate, so none is a warning.
                0 or 22 or 32 or 45 or 47 => DeviceDriverState.Ok,
                28 => DeviceDriverState.Missing,
                _ => DeviceDriverState.Problem,
            };
        }

        public static DeviceKind GetKind(PnpDevice device)
        {
            // The bus reports what a device is even when it has no driver, so prefer that.
            foreach (string id in device.HardwareIds.Concat(device.CompatibleIds))
            {
                Match pci = Regex.Match(id, @"&CC_([0-9A-F]{4})|\\CC_([0-9A-F]{4})", RegexOptions.IgnoreCase);
                if (pci.Success)
                {
                    return GetPciKind((pci.Groups[1].Success ? pci.Groups[1] : pci.Groups[2]).Value.ToUpperInvariant());
                }

                Match usb = Regex.Match(id, @"[\\&]Class_([0-9A-F]{2})(?:&SubClass_([0-9A-F]{2}))?", RegexOptions.IgnoreCase);
                if (usb.Success)
                {
                    DeviceKind kind = GetUsbKind(usb.Groups[1].Value.ToUpperInvariant(), usb.Groups[2].Value);
                    if (kind != DeviceKind.Unknown)
                    {
                        return kind;
                    }
                }
            }

            if (device.InstanceId.StartsWith("HDAUDIO\\", StringComparison.OrdinalIgnoreCase))
            {
                return DeviceKind.Audio;
            }

            return device.PnpClass.ToUpperInvariant() switch
            {
                "DISPLAY" => DeviceKind.Graphics,
                "BLUETOOTH" => DeviceKind.Bluetooth,
                "MEDIA" => DeviceKind.Audio,
                "CAMERA" or "IMAGE" => DeviceKind.Camera,
                "USB" => DeviceKind.Usb,
                "SCSIADAPTER" or "HDC" => DeviceKind.Storage,
                _ => DeviceKind.Unknown,
            };
        }

        private static DeviceKind GetPciKind(string classCode) => classCode switch
        {
            "0200" => DeviceKind.Ethernet,
            "0280" => DeviceKind.WiFi,
            "0D11" => DeviceKind.Bluetooth,
            "0C03" => DeviceKind.Usb,
            "0C80" or "1180" => DeviceKind.SerialIo,
            "0C05" or "0780" => DeviceKind.Chipset,
            _ when classCode.StartsWith("01", StringComparison.Ordinal) => DeviceKind.Storage,
            _ when classCode.StartsWith("03", StringComparison.Ordinal) => DeviceKind.Graphics,
            _ when classCode is "0401" or "0403" => DeviceKind.Audio,
            _ when classCode.StartsWith("06", StringComparison.Ordinal) => DeviceKind.Chipset,
            _ when classCode.StartsWith("08", StringComparison.Ordinal) => DeviceKind.Chipset,
            _ => DeviceKind.Unknown,
        };

        private static DeviceKind GetUsbKind(string classCode, string subClass) => classCode switch
        {
            "01" => DeviceKind.Audio,
            "08" => DeviceKind.Storage,
            "0E" => DeviceKind.Camera,
            "E0" when subClass is "" or "01" => DeviceKind.Bluetooth,
            _ => DeviceKind.Unknown,
        };

        /// <summary>The part of the device ID that identifies the model, such as PCI\VEN_10EC&amp;DEV_8168.</summary>
        public static string GetSearchId(PnpDevice device)
        {
            string id = device.HardwareIds.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
                ?? string.Join('\\', device.InstanceId.Split('\\').Take(2));
            Match match = Regex.Match(
                id,
                @"^[^\\]+\\(?:FUNC_[0-9A-F]+&)?(?:VEN_\w+&DEV_\w+|VID_\w+&PID_\w+)",
                RegexOptions.IgnoreCase);
            return match.Success ? match.Value : id;
        }

        public static string? GetChipVendor(PnpDevice device)
        {
            Match match = Regex.Match(GetSearchId(device), @"(?:VEN|VID)_([0-9A-F]{4})(?![0-9A-Z])", RegexOptions.IgnoreCase);
            return match.Success && ChipVendors.TryGetValue(match.Groups[1].Value, out string? vendor) ? vendor : null;
        }

        /// <summary>
        /// Finds where the PC or motherboard maker publishes drivers. Self-built PCs often report a
        /// placeholder as the system maker, so the motherboard maker is tried as well.
        /// </summary>
        public static SupportSite? GetComputerSupport(params string?[] manufacturers)
        {
            foreach (string? manufacturer in manufacturers)
            {
                foreach ((string match, SupportSite site) in ComputerMakers)
                {
                    if (manufacturer?.TrimStart().StartsWith(match, StringComparison.OrdinalIgnoreCase) == true)
                    {
                        return site;
                    }
                }
            }

            return null;
        }
    }
}
