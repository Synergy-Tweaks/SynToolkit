#nullable enable

using System;
using System.Runtime.InteropServices;

namespace SynToolkit.Services.GpuTuning.Adlx;

/// <summary>
/// Loads the installed AMD ADLX runtime from the driver DLL. Init failure is
/// reported to callers so the tuner can fall back to monitoring-only.
/// </summary>
internal sealed class AdlxSession : IDisposable
{
    private IntPtr _module;
    private AdlxNative.AdlxTerminateFn? _terminate;
    private bool _initialized;

    public IntPtr System { get; private set; }
    public string? InitError { get; private set; }

    public bool TryInitialize()
    {
        if (_initialized)
        {
            return System != IntPtr.Zero;
        }

        _initialized = true;
        string dllName = Environment.Is64BitProcess ? "amdadlx64.dll" : "amdadlx32.dll";
        _module = AdlxNative.LoadLibrary(dllName);
        if (_module == IntPtr.Zero)
        {
            InitError = $"The AMD ADLX library ({dllName}) was not found.";
            return false;
        }

        try
        {
            IntPtr queryPtr = AdlxNative.GetProcAddress(_module, "ADLXQueryFullVersion");
            IntPtr initPtr = AdlxNative.GetProcAddress(_module, "ADLXInitialize");
            IntPtr terminatePtr = AdlxNative.GetProcAddress(_module, "ADLXTerminate");
            IntPtr incompatiblePtr = AdlxNative.GetProcAddress(_module, "ADLXInitializeWithIncompatibleDriver");

            if (initPtr == IntPtr.Zero || terminatePtr == IntPtr.Zero)
            {
                InitError = "The AMD ADLX library is missing required entry points.";
                return false;
            }

            ulong version = AdlxNative.HeaderFullVersion;
            if (queryPtr != IntPtr.Zero)
            {
                var query = Marshal.GetDelegateForFunctionPointer<AdlxNative.AdlxQueryFullVersionFn>(queryPtr);
                if (AdlxNative.Succeeded(query(out ulong dllVersion)) && dllVersion != 0)
                {
                    version = dllVersion;
                }
            }

            var initialize = Marshal.GetDelegateForFunctionPointer<AdlxNative.AdlxInitializeFn>(initPtr);
            _terminate = Marshal.GetDelegateForFunctionPointer<AdlxNative.AdlxTerminateFn>(terminatePtr);

            int result = initialize(version, out IntPtr system);
            if (!AdlxNative.Succeeded(result) && incompatiblePtr != IntPtr.Zero)
            {
                initialize = Marshal.GetDelegateForFunctionPointer<AdlxNative.AdlxInitializeFn>(incompatiblePtr);
                result = initialize(version, out system);
            }

            if (!AdlxNative.Succeeded(result) || system == IntPtr.Zero)
            {
                InitError = $"ADLX initialization failed ({result}).";
                return false;
            }

            System = system;
            return true;
        }
        catch (Exception exception)
        {
            InitError = exception.Message;
            return false;
        }
    }

    public void Dispose()
    {
        try
        {
            _terminate?.Invoke();
        }
        catch
        {
            // Ignore terminate failures during process teardown.
        }

        if (_module != IntPtr.Zero)
        {
            AdlxNative.FreeLibrary(_module);
            _module = IntPtr.Zero;
        }

        System = IntPtr.Zero;
    }
}
