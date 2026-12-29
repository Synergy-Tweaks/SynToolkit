#nullable enable

using System;
using System.IO;
using System.Collections.Generic;
using Microsoft.Win32;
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

    public string? RuntimePath { get; private set; }

    internal static string? DriverDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return null;
        var root = Path.Combine(Environment.SystemDirectory, @"DriverStore\FileRepository") + Path.DirectorySeparatorChar;
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        return directory != null && directory.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? directory : null;
    }

    internal static IEnumerable<string> RuntimePaths(string name)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var system = Path.Combine(Environment.SystemDirectory, name);
        // Only use directories referenced by the currently mapped AMD display driver.
        // Never probe arbitrary DLLs on PATH or inactive packages in FileRepository.
        try
        {
            using var map = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\VIDEO");
            const string prefix = @"\Registry\Machine\";
            foreach (var key in map?.GetValueNames() ?? [])
            {
                if (map!.GetValue(key) is not string link || !link.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                using var adapter = Registry.LocalMachine.OpenSubKey(link[prefix.Length..]);
                if (adapter?.GetValue("MatchingDeviceId") is not string id ||
                    !id.StartsWith(@"PCI\VEN_1002", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var field in new[] { "UserModeDriverName", "UserModeDriverNameWoW", "OpenGLDriverName" })
                {
                    string[] files = adapter.GetValue(field) switch
                    {
                        string[] values => values,
                        string value => [value],
                        _ => [],
                    };
                    foreach (var file in files)
                    {
                        if (DriverDirectory(file) is not string directory) continue;
                        paths.Add(Path.Combine(directory, name));
                        var parent = Path.GetDirectoryName(directory);
                        if (parent != null && DriverDirectory(Path.Combine(parent, name)) != null)
                            paths.Add(Path.Combine(parent, name));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or global::System.Security.SecurityException)
        {
            // System32 remains available when registry access is restricted.
        }
        yield return system;
        foreach (var path in paths) yield return path;
    }

    public bool TryInitialize()
    {
        if (_initialized)
        {
            return System != IntPtr.Zero;
        }

        _initialized = true;
        string dllName = Environment.Is64BitProcess ? "amdadlx64.dll" : "amdadlx32.dll";
        const uint searchDllDirectory = 0x100, searchSystem32 = 0x800;
        foreach (var path in RuntimePaths(dllName))
        {
            if (!File.Exists(path)) continue;
            _module = AdlxNative.LoadLibraryEx(path, IntPtr.Zero, searchDllDirectory | searchSystem32);
            if (_module != IntPtr.Zero)
            {
                RuntimePath = path;
                InitError = null;
                break;
            }
            int error = Marshal.GetLastWin32Error();
            InitError = $"{dllName} was found but could not load (Windows error {error}). " +
                (error == 126 ? "A dependency may be missing. " : "") + "Repair the AMD display driver.";
        }
        if (_module == IntPtr.Zero)
        {
            InitError ??= $"{dllName} was not found in Windows or the active AMD driver package. Check for an ADLX-capable driver from your system manufacturer.";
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

            if (!AdlxNative.Succeeded(result) && system == IntPtr.Zero)
            {
                var legacy2 = AdlxNative.GetProcAddress(_module, "ADLXInitializeWithIncompatibleDriver2");
                var legacy = AdlxNative.GetProcAddress(_module, "ADLXInitializeWithIncompatibleDriver");
                if (legacy2 != IntPtr.Zero)
                    result = Marshal.GetDelegateForFunctionPointer<AdlxNative.AdlxInitialize2Fn>(legacy2)(version, out system, out _);
                else if (legacy != IntPtr.Zero)
                    result = Marshal.GetDelegateForFunctionPointer<AdlxNative.AdlxInitializeFn>(legacy)(version, out system);
            }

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
