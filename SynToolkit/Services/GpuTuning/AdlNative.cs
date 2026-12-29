using System;
using System.Runtime.InteropServices;

namespace SynToolkit.Services.GpuTuning;

// AMD ADL SDK adl_structures.h, Windows x64. Clock units are 10 kHz.
internal static class AdlNative
{
    private const string Dll = "atiadlxx.dll";
    internal delegate IntPtr Allocate(int bytes);
    internal static readonly Allocate Allocator = Marshal.AllocHGlobal;

    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_Main_Control_Create(Allocate alloc, int present, out IntPtr context);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_Main_Control_Destroy(IntPtr context);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr context, out int count);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_Adapter_AdapterInfo_Get(IntPtr context, [Out] byte[] buffer, int size);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_Overdrive_Caps(IntPtr context, int gpu, out int supported, out int enabled, out int version);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_OverdriveN_CapabilitiesX2_Get(IntPtr context, int gpu, [Out] int[] caps);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_OverdriveN_PerformanceStatus_Get(IntPtr context, int gpu, [Out] int[] status);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_OverdriveN_SystemClocksX2_Get(IntPtr context, int gpu, [In, Out] int[] levels);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_OverdriveN_MemoryClocksX2_Get(IntPtr context, int gpu, [In, Out] int[] levels);

    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_OverdriveN_PowerLimit_Get(IntPtr context, int gpu, [In, Out] int[] data);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_OverdriveN_FanControl_Get(IntPtr context, int gpu, [In, Out] int[] data);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_OverdriveN_PowerLimit_Set(IntPtr context, int gpu, [In, Out] int[] data);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_OverdriveN_FanControl_Set(IntPtr context, int gpu, [In, Out] int[] data);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_OverdriveN_SystemClocksX2_Set(IntPtr context, int gpu, [In, Out] int[] data);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_OverdriveN_MemoryClocksX2_Set(IntPtr context, int gpu, [In, Out] int[] data);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_Adapter_ASICFamilyType_Get(IntPtr context, int gpu, out int type, out int valid);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int ADL2_OverdriveN_Temperature_Get(IntPtr context, int gpu, int sensor, out int temperature);
}
