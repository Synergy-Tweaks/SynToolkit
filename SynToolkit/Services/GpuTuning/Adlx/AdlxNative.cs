#nullable enable

using System;
using System.Runtime.InteropServices;

namespace SynToolkit.Services.GpuTuning.Adlx;

internal static class AdlxNative
{
    internal const int AdlxOk = 0;
    internal const int AdlxAlreadyEnabled = 1;
    internal const int AdlxAlreadyInitialized = 2;
    internal const int AdlxNotSupported = 12;
    internal const int AdlxResetNeeded = 18;

    internal const ulong HeaderFullVersion =
        (2ul << 48) | (0ul << 32) | (0ul << 16) | 125ul;

    internal static bool Succeeded(int result) =>
        result is AdlxOk or AdlxAlreadyEnabled or AdlxAlreadyInitialized;

    [StructLayout(LayoutKind.Sequential)]
    internal struct AdlxIntRange
    {
        public int MinValue;
        public int MaxValue;
        public int Step;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int AdlxQueryFullVersionFn(out ulong fullVersion);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int AdlxInitialize2Fn(ulong version, out IntPtr system, out IntPtr mapping);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int AdlxInitializeFn(ulong version, out IntPtr system);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int AdlxTerminateFn();

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    internal delegate int QueryInterfaceFn(IntPtr pThis, string interfaceId, out IntPtr ppInterface);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int AcquireFn(IntPtr pThis);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int ReleaseFn(IntPtr pThis);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int SystemGetGpusFn(IntPtr pThis, out IntPtr ppGpus);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int SystemGetGpuTuningServicesFn(IntPtr pThis, out IntPtr ppServices);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int SystemGetPerformanceMonitoringServicesFn(IntPtr pThis, out IntPtr ppServices);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate uint ListSizeFn(IntPtr pThis);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int GpuListAtFn(IntPtr pThis, uint location, out IntPtr ppItem);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int GpuStringFn(IntPtr pThis, out IntPtr value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int GpuUniqueIdFn(IntPtr pThis, out int uniqueId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int GpuTypeFn(IntPtr pThis, out int gpuType);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int TuningIsSupportedFn(IntPtr pThis, IntPtr gpu, out byte supported);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int TuningGetInterfaceFn(IntPtr pThis, IntPtr gpu, out IntPtr ppInterface);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int TuningResetToFactoryFn(IntPtr pThis, IntPtr gpu);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int GetRangeFn(IntPtr pThis, out AdlxIntRange range);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int GetIntFn(IntPtr pThis, out int value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int SetIntFn(IntPtr pThis, int value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int GetSupportedFlagFn(IntPtr pThis, out byte supported);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int GetByteFn(IntPtr pThis, out byte value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int SetByteFn(IntPtr pThis, byte value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int VoidThisFn(IntPtr pThis);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int PerfGetSupportedFn(IntPtr pThis, IntPtr gpu, out IntPtr ppSupport);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int PerfGetCurrentGpuMetricsFn(IntPtr pThis, IntPtr gpu, out IntPtr ppMetrics);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int MetricsGetIntFn(IntPtr pThis, out int data);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int MetricsGetDoubleFn(IntPtr pThis, out double data);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int GetRangesFn(IntPtr pThis, out AdlxIntRange speedRange, out AdlxIntRange temperatureRange);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int GetStatesFn(IntPtr pThis, out IntPtr ppStates);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int SetStatesFn(IntPtr pThis, IntPtr states);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int StateListAtFn(IntPtr pThis, uint location, out IntPtr ppItem);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int ValidateStatesFn(IntPtr pThis, IntPtr states, out int errorIndex);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr file, uint flags);

    [DllImport("kernel32", CharSet = CharSet.Ansi, SetLastError = true)]
    internal static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool FreeLibrary(IntPtr hModule);

    internal static T GetMethod<T>(IntPtr instance, int index) where T : Delegate
    {
        if (instance == IntPtr.Zero)
        {
            throw new InvalidOperationException("ADLX interface pointer is null.");
        }

        IntPtr vtbl = Marshal.ReadIntPtr(instance);
        IntPtr fn = Marshal.ReadIntPtr(vtbl, index * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fn);
    }

    internal static void Release(IntPtr instance)
    {
        if (instance == IntPtr.Zero)
        {
            return;
        }

        try
        {
            GetMethod<ReleaseFn>(instance, 1)(instance);
        }
        catch
        {
            // Driver teardown must never crash the tuner page.
        }
    }

    internal static bool TryQueryInterface(IntPtr instance, string iid, out IntPtr queried)
    {
        queried = IntPtr.Zero;
        if (instance == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            int result = GetMethod<QueryInterfaceFn>(instance, 2)(instance, iid, out queried);
            return Succeeded(result) && queried != IntPtr.Zero;
        }
        catch
        {
            queried = IntPtr.Zero;
            return false;
        }
    }

    internal static string? ReadAnsi(IntPtr pointer)
    {
        if (pointer == IntPtr.Zero)
        {
            return null;
        }

        return Marshal.PtrToStringAnsi(pointer);
    }
}
