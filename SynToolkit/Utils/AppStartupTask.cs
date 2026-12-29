#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32.TaskScheduler;
using ScheduledTask = Microsoft.Win32.TaskScheduler.Task;

namespace SynToolkit.Utils;

/// <summary>
/// Registers SynToolkit as a current-user logon scheduled task so an elevated
/// unpackaged build can start without a UAC prompt.
/// </summary>
internal static class AppStartupTask
{
    internal const string TaskName = "SynToolkitStartup";
    internal const string StartupArgument = "--startup";
    internal const string RepairArgument = "--repair-startup-task";

    public static bool IsEnabled()
    {
        using TaskService taskService = new();
        ScheduledTask? task = taskService.GetTask(TaskName);
        return task is not null && task.Enabled;
    }

    public static void Enable()
    {
        RegisterCurrentTask();
        if (!IsEnabled())
        {
            throw new InvalidOperationException("The SynToolkit startup task was not created.");
        }
    }

    public static void Disable()
    {
        using TaskService taskService = new();
        if (taskService.GetTask(TaskName) is null)
        {
            return;
        }

        taskService.RootFolder.DeleteTask(TaskName, exceptionOnNotExists: false);
        if (taskService.GetTask(TaskName) is not null)
        {
            throw new InvalidOperationException("The SynToolkit startup task could not be removed.");
        }
    }

    /// <summary>
    /// Recreates the startup task when it exists but no longer matches this executable.
    /// Does nothing when the user has not enabled run-at-startup.
    /// </summary>
    public static void TryRepairIfNeeded()
    {
        try
        {
            using TaskService taskService = new();
            ScheduledTask? task = taskService.GetTask(TaskName);
            if (task is null)
            {
                return;
            }

            if (!NeedsRepair(task))
            {
                return;
            }

            App.logger.Info("[StartupTask] Repairing the run-at-startup task for the current executable.");
            RegisterCurrentTask();
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, "[StartupTask] Unable to repair the run-at-startup task.");
        }
    }

    public static void RepairExistingOrExit()
    {
        try
        {
            TryRepairIfNeeded();
        }
        finally
        {
            Environment.Exit(0);
        }
    }

    private static void RegisterCurrentTask()
    {
        string executablePath = GetExecutablePath();
        string workingDirectory = Path.GetDirectoryName(executablePath)
            ?? AppContext.BaseDirectory;
        string userId = GetCurrentUserId();

        using TaskService taskService = new();
        TaskDefinition definition = taskService.NewTask();
        definition.RegistrationInfo.Description = "Starts SynToolkit when this user signs in.";
        definition.RegistrationInfo.Author = "SynToolkit";

        definition.Principal.UserId = userId;
        definition.Principal.LogonType = TaskLogonType.InteractiveToken;
        definition.Principal.RunLevel = TaskRunLevel.Highest;

        definition.Triggers.Add(new LogonTrigger
        {
            UserId = userId,
            Enabled = true
        });

        definition.Actions.Add(new ExecAction(executablePath, StartupArgument, workingDirectory));

        definition.Settings.Enabled = true;
        definition.Settings.DisallowStartIfOnBatteries = false;
        definition.Settings.StopIfGoingOnBatteries = false;
        definition.Settings.ExecutionTimeLimit = TimeSpan.Zero;
        definition.Settings.StartWhenAvailable = false;
        definition.Settings.MultipleInstances = TaskInstancesPolicy.IgnoreNew;
        definition.Settings.AllowDemandStart = true;

        taskService.RootFolder.RegisterTaskDefinition(
            TaskName,
            definition,
            TaskCreation.CreateOrUpdate,
            userId,
            password: null,
            TaskLogonType.InteractiveToken);
    }

    private static bool NeedsRepair(ScheduledTask task)
    {
        try
        {
            if (!task.Enabled)
            {
                return false;
            }

            TaskDefinition definition = task.Definition;
            if (definition.Principal.RunLevel != TaskRunLevel.Highest)
            {
                return true;
            }

            if (definition.Settings.DisallowStartIfOnBatteries ||
                definition.Settings.StopIfGoingOnBatteries ||
                !IsUnlimitedExecutionTime(definition.Settings.ExecutionTimeLimit))
            {
                return true;
            }

            bool hasCurrentUserLogon = definition.Triggers
                .OfType<LogonTrigger>()
                .Any(trigger => trigger.Enabled);
            if (!hasCurrentUserLogon)
            {
                return true;
            }

            ExecAction? action = definition.Actions.OfType<ExecAction>().FirstOrDefault();
            if (action is null)
            {
                return true;
            }

            string expectedPath = GetExecutablePath();
            string expectedDirectory = Path.GetDirectoryName(expectedPath) ?? AppContext.BaseDirectory;
            return !PathsEqual(action.Path, expectedPath) ||
                   !PathsEqual(action.WorkingDirectory, expectedDirectory) ||
                   !ArgumentsMatch(action.Arguments);
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, "[StartupTask] Unable to inspect the existing run-at-startup task.");
            return true;
        }
    }

    private static bool IsUnlimitedExecutionTime(TimeSpan executionTimeLimit)
    {
        return executionTimeLimit == TimeSpan.Zero ||
               executionTimeLimit == Timeout.InfiniteTimeSpan;
    }

    private static string GetExecutablePath()
    {
        string? processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
        {
            processPath = typeof(App).Assembly.Location;
        }

        if (string.IsNullOrWhiteSpace(processPath))
        {
            throw new InvalidOperationException("Unable to resolve the SynToolkit executable path.");
        }

        return Path.GetFullPath(Unquote(processPath));
    }

    private static string GetCurrentUserId()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        if (!string.IsNullOrWhiteSpace(identity.Name))
        {
            return identity.Name;
        }

        return Environment.UserDomainName + "\\" + Environment.UserName;
    }

    private static bool PathsEqual(string? left, string? right)
    {
        string normalizedLeft = NormalizePath(left);
        string normalizedRight = NormalizePath(right);
        return string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePath(string? path)
    {
        string unquoted = Unquote(path);
        if (string.IsNullOrWhiteSpace(unquoted))
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(unquoted);
        }
        catch (Exception)
        {
            return unquoted;
        }
    }

    private static bool ArgumentsMatch(string? arguments)
    {
        string normalized = Unquote(arguments).Trim();
        return string.Equals(normalized, StartupArgument, StringComparison.OrdinalIgnoreCase);
    }

    private static string Unquote(string? value)
    {
        string text = (value ?? string.Empty).Trim();
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
        {
            return text[1..^1].Trim();
        }

        return text;
    }
}
