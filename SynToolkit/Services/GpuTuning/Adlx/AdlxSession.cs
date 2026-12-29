#nullable enable

using System;
using System.IO;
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
        _module = AdlxNative.LoadLibrary(Path.Combine(Environment.SystemDirectory, dllName));
        if (_module == IntPtr.Zero)
        {
            InitError = $"The AMD ADLX library ({dllName}) could not be loaded (Windows error {Marshal.GetLastWin32Error()}).";
            return false;
        }

        try
        {
            IntPtr queryPtr = AdlxNative.GetProcAddress(_module, "ADLXQueryFullVersion");
            IntPtr initPtr = AdlxNative.GetProcAddress(_module, "ADLXInitialize");
            IntPtr terminatePtr = AdlxNative.GetProcAddress(_module, "ADLXTerminate");
            IntPtr init2Ptr = AdlxNative.GetProcAddress(_module, "ADLXInitialize2");
            if ((init2Ptr == IntPtr.Zero && initPtr == IntPtr.Zero) || terminatePtr == IntPtr.Zero)
            {
                InitError = "The AMD ADLX library is missing required entry points.";
                return false;
            }

            ulong version = AdlxNative.HeaderFullVersion;
            if (queryPtr != IntPtr.Zero)
            {
                var query = Marshal.GetDelegateForFunctionPointer<AdlxNative.AdlxQueryFullVersionFn>(queryPtr);
                if (AdlxNative.Succeeded(query(out ulong installed)) && installed != 0)
                {
                    version = Math.Min(version, installed);
                }
            }

            IntPtr system;
            int result = init2Ptr != IntPtr.Zero
                ? Marshal.GetDelegateForFunctionPointer<AdlxNative.AdlxInitialize2Fn>(init2Ptr)(version, out system, out _)
                : Marshal.GetDelegateForFunctionPointer<AdlxNative.AdlxInitializeFn>(initPtr)(version, out system);

            if (!AdlxNative.Succeeded(result) || system == IntPtr.Zero)
            {
                InitError = $"ADLX initialization failed ({result}).";
                return false;
            }

            if (result != AdlxNative.AdlxAlreadyInitialized)
            {
                _terminate = Marshal.GetDelegateForFunctionPointer<AdlxNative.AdlxTerminateFn>(terminatePtr);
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
            _terminate = null;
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
