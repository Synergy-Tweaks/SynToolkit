using SynToolkit.Services.Drivers;

namespace SynToolkit.SystemInformationTests;

internal static class DeviceDriverStatusTests
{
    private const string Lan = @"PCI\VEN_10EC&DEV_8168&SUBSYS_208F1043&REV_15\01000000684CE00000";

    public static void OnlyMissingAndBrokenDevicesWarn()
    {
        Check(DeviceDriverState.Missing, DeviceDriverStatus.GetState(Lan, 28), "code 28");
        foreach (uint code in new uint[] { 1, 10, 24, 31, 39, 43, 52 })
        {
            Check(DeviceDriverState.Problem, DeviceDriverStatus.GetState(Lan, code), $"code {code}");
        }

        // Disabled, unplugged, or ejected devices are deliberate.
        foreach (uint code in new uint[] { 0, 22, 32, 45, 47 })
        {
            Check(DeviceDriverState.Ok, DeviceDriverStatus.GetState(Lan, code), $"code {code}");
        }

        foreach (string id in new[] { @"ROOT\AMDLOG\0000", @"SWD\MMDEVAPI\X", @"BTHENUM\{0000}\1", @"root\kdnic\0000" })
        {
            Check(DeviceDriverState.Ok, DeviceDriverStatus.GetState(id, 28), id);
        }
    }

    public static void KindComesFromTheBus()
    {
        Check(DeviceKind.Ethernet, Kind(Lan, @"PCI\VEN_10EC&CC_020000", @"PCI\CC_0200"), "LAN");
        Check(DeviceKind.WiFi, Kind(@"PCI\VEN_14C3&DEV_7922\1", @"PCI\VEN_14C3&CC_028000"), "Wi-Fi");
        Check(DeviceKind.Graphics, Kind(@"PCI\VEN_10DE&DEV_2D58\1", @"PCI\CC_0302"), "graphics");
        Check(DeviceKind.Chipset, Kind(@"PCI\VEN_1022&DEV_790B\1", @"PCI\CC_0C0500"), "SMBus");
        Check(DeviceKind.Audio, Kind(@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0256\1"), "audio");
        Check(DeviceKind.Bluetooth, Kind(@"USB\VID_0489&PID_E0F6&MI_00\1", @"USB\COMPAT_VID_0489&Class_e0&SubClass_01&Prot_01"), "Bluetooth");
        Check(DeviceKind.Camera, Kind(@"USB\VID_3277&PID_0096\1", @"USB\Class_0e&SubClass_03"), "camera");
        Check(DeviceKind.Unknown, Kind(@"USB\VID_27C6&PID_521D\1", @"USB\Class_FF"), "vendor-specific USB");
        Check(DeviceKind.Unknown, Kind(@"ACPI\ABC0001\1"), "ACPI");
    }

    public static void IdentifiesTheModelAndMaker()
    {
        PnpDevice lan = Device(Lan, @"PCI\VEN_10EC&DEV_8168&SUBSYS_208F1043&REV_15");
        Check(@"PCI\VEN_10EC&DEV_8168", DeviceDriverStatus.GetSearchId(lan), "PCI ID");
        Check("Realtek", DeviceDriverStatus.GetChipVendor(lan), "PCI vendor");

        PnpDevice audio = Device(@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0256&SUBSYS_1\1", @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0256&SUBSYS_1");
        Check(@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0256", DeviceDriverStatus.GetSearchId(audio), "audio ID");

        PnpDevice usb = Device(@"USB\VID_0E8D&PID_0608&MI_00\7&1");
        Check(@"USB\VID_0E8D&PID_0608", DeviceDriverStatus.GetSearchId(usb), "USB ID without hardware IDs");
        Check("MediaTek", DeviceDriverStatus.GetChipVendor(usb), "USB vendor");

        PnpDevice acpi = Device(@"ACPI\AMDI0010\3", @"ACPI\VEN_AMDI&DEV_0010");
        Check(@"ACPI\VEN_AMDI&DEV_0010", DeviceDriverStatus.GetSearchId(acpi), "ACPI ID");
        Check(null, DeviceDriverStatus.GetChipVendor(acpi), "ACPI vendor");

        Check("ASUS", DeviceDriverStatus.GetComputerSupport("ASUSTeK COMPUTER INC.", null)?.Name, "laptop maker");
        Check("MSI", DeviceDriverStatus.GetComputerSupport("System manufacturer", "Micro-Star International Co., Ltd.")?.Name, "board maker");
        Check(null, DeviceDriverStatus.GetComputerSupport("To Be Filled By O.E.M.", null)?.Name, "unknown maker");
    }

    private static DeviceKind Kind(string instanceId, params string[] compatibleIds) =>
        DeviceDriverStatus.GetKind(new PnpDevice("", instanceId, "", [], compatibleIds, 28));

    private static PnpDevice Device(string instanceId, params string[] hardwareIds) =>
        new("", instanceId, "", hardwareIds, [], 28);

    private static void Check<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{what}: expected {expected}, got {actual}.");
        }
    }
}
