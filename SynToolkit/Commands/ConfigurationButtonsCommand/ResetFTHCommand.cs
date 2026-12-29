#nullable enable

using System;
using System.Threading.Tasks;
using SynToolkit.Utils;

namespace SynToolkit.Commands.ConfigurationButtonsCommand
{
    /// <summary>
    /// Clears the list of apps the Fault Tolerant Heap is active for, with the command from
    /// https://learn.microsoft.com/windows/win32/win7appqual/fault-tolerant-heap
    /// </summary>
    public class ResetFTHCommand : AsyncCommandBase
    {
        protected override async Task ExecuteAsync(object? parameter)
        {
            CommandResult result = await Task.Run(() => CommandPromptHelper.RunProcessResult(
                "rundll32.exe",
                ["fthsvc.dll,FthSysprepSpecialize"]));
            if (!result.Succeeded)
            {
                throw new InvalidOperationException($"The FTH reset failed: {result.CombinedOutput}");
            }

            App.ReportConfigurationActionSuccess("Fault Tolerant Heap entries were reset.");
        }
    }
}
