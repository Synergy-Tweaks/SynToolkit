using System;
using System.Threading.Tasks;

namespace SynToolkit.Utils
{
    public static class ComputerStateHelper
    {
        public static void LogOffComputer()
        {
            CommandResult result = CommandPromptHelper.RunProcessResult(
                "logoff.exe",
                [],
                timeoutMilliseconds: 15_000);

            if (!result.Succeeded)
            {
                throw new InvalidOperationException($"Windows could not sign out: {result.CombinedOutput}");
            }
        }

        public static void RestartComputer()
        {
            CommandResult result = CommandPromptHelper.RunProcessResult(
                "shutdown.exe",
                ["/r", "/t", "0"],
                timeoutMilliseconds: 15_000);

            if (!result.Succeeded)
            {
                throw new InvalidOperationException($"Windows could not schedule a restart: {result.CombinedOutput}");
            }
        }

        public static async Task RestartToBiosAsync()
        {
            CommandResult result = await Task.Run(() => CommandPromptHelper.RunProcessResult(
                "shutdown.exe",
                ["/r", "/fw", "/t", "0"],
                timeoutMilliseconds: 15_000));

            if (!result.Succeeded)
            {
                App.logger.Error($"Windows could not restart to the firmware settings: {result.CombinedOutput}");
            }
        }

        public static void RestartApp()
        {
            App.RestartApp();
        }
    }
}
