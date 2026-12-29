#nullable enable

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
    /// Creates or updates the logon task. Throws when Windows refuses it, because the
    /// registers go back to their defaults at the next restart without the task.
    /// </summary>
    public static void EnsureExists()
    {
        string executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("The path of SynToolkit.exe is unknown.");
        RequireSuccess(RunSchtasks(BuildCreateArguments(executable)));
    }

    /// <summary>
    /// Removes the logon task when IMOD is re-enabled (Windows default).
    /// </summary>
    public static void Remove()
    {
        if (RunSchtasks(["/Query", "/TN", TaskName]).ExitCode == 0)
        {
            RequireSuccess(RunSchtasks(["/Delete", "/F", "/TN", TaskName]));
        }
    }

    /// <summary>
    /// The path is quoted inside the /TR value, otherwise the task command ends at the space
    /// in "Program Files". The app already requires an administrator account, so HIGHEST runs
    /// the re-apply at logon without a UAC prompt.
    /// </summary>
    internal static string[] BuildCreateArguments(string executable) =>
    [
        "/Create", "/F", "/TN", TaskName, "/SC", "ONLOGON", "/RL", "HIGHEST",
        "/TR", $"\"{executable}\" {ApplyArgument}",
    ];

    private static CommandResult RunSchtasks(string[] arguments) =>
        CommandPromptHelper.RunProcessResult("schtasks.exe", arguments, 15_000);

    private static void RequireSuccess(CommandResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"schtasks failed (exit {result.ExitCode}): {result.CombinedOutput}");
        }
    }
}
