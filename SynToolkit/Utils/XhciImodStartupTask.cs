#nullable enable

using System.Diagnostics;

namespace SynToolkit.Utils;

/// <summary>
/// Manages the logon scheduled task that re-applies the XHCI IMOD disable.
///
/// IMOD registers are volatile hardware state: they reset to their default
/// (moderation enabled) on every reboot, so a disable can only persist when
/// something re-writes it at logon (same approach as AutoOS StartupStage).
/// </summary>
internal static class XhciImodStartupTask
{
    internal const string TaskName = "SynToolkitImodReapply";
    internal const string ApplyArgument = "--apply-imod";

    /// <summary>
    /// Creates or updates the logon task. Best effort: the immediate register
    /// write has already succeeded, a failure here only costs persistence.
    /// </summary>
    public static void TryEnsureExists()
    {
        try
        {
            string executable = Environment.ProcessPath
                ?? typeof(App).Assembly.Location;
            // The app already requires an administrator account, so HIGHEST
            // runs the re-apply silently at logon without a UAC prompt.
            RunSchtasks($"/Create /F /TN {TaskName} /SC ONLOGON /RL HIGHEST /TR \"\"{executable}\" {ApplyArgument}\"");
        }
        catch (Exception ex)
        {
            App.logger.Warn($"[XhciImod] Could not register the logon re-apply task; the disable will not survive reboot: {ex.Message}");
        }
    }

    /// <summary>
    /// Removes the logon task when IMOD is re-enabled (Windows default).
    /// </summary>
    public static void TryRemove()
    {
        try
        {
            RunSchtasks($"/Delete /F /TN {TaskName}");
        }
        catch (Exception ex)
        {
            App.logger.Warn($"[XhciImod] Could not remove the logon re-apply task: {ex.Message}");
        }
    }

    private static void RunSchtasks(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("schtasks", arguments)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
        });
        if (process is null)
        {
            throw new InvalidOperationException("schtasks.exe could not be started.");
        }

        string error = process.StandardError.ReadToEnd();
        process.WaitForExit(15000);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"schtasks failed (exit {process.ExitCode}): {error.Trim()}");
        }
    }
}
