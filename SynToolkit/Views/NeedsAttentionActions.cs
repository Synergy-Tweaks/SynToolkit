#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using SynToolkit.Services;
using SynToolkit.Utils;
using SynToolkit.ViewModels;
using Windows.System;

namespace SynToolkit.Views;

/// <param name="Message">Text to show, or null when the action only opened something.</param>
internal sealed record NeedsAttentionActionResult(bool Succeeded, string? Message = null);

/// <summary>Runs the action offered by an attention item, from any page that lists them.</summary>
internal static class NeedsAttentionActions
{
    public static async Task<NeedsAttentionActionResult> RunAsync(
        NeedsAttentionItem item,
        CancellationToken cancellationToken)
    {
        MainWindow? window = App.m_window as MainWindow;
        switch (item.Action)
        {
            case NeedsAttentionAction.OpenDrivesCleaner:
                window?.NavigateToPage(typeof(DrivesCleanerPage), "SynToolkit.Views.DrivesCleanerPage");
                break;
            case NeedsAttentionAction.CreateRestorePoint:
                window?.NavigateToPage(typeof(ConfigPage), "Troubleshooting");
                break;
            case NeedsAttentionAction.SyncWindowsClock:
                string? error = await NeedsAttentionService.SyncWindowsClockAsync(cancellationToken);
                return new NeedsAttentionActionResult(
                    error is null,
                    error ?? App.GetValueFromItemList("NeedsAttention_ClockSynchronized"));
            case NeedsAttentionAction.OpenInstaller:
                window?.NavigateToPage(
                    typeof(AppFetchPage),
                    "SynToolkit.Views.AppFetchPage",
                    new InstallerNavigationRequest(item.ActionTarget ?? string.Empty));
                break;
            case NeedsAttentionAction.OpenGraphicsDriverPage:
                if (Uri.TryCreate(item.ActionTarget, UriKind.Absolute, out Uri? driverUri))
                {
                    await Launcher.LaunchUriAsync(driverUri);
                }
                break;
            case NeedsAttentionAction.OpenGpuPage:
                window?.NavigateToPage(typeof(GpuPage), "SynToolkit.Views.GpuPage");
                break;
            case NeedsAttentionAction.FindDriver:
                // The choices are on the attention page, which handles this action itself.
                window?.NavigateToPage(typeof(NeedsAttentionPage), "SynToolkit.Views.NeedsAttentionPage");
                break;
            case NeedsAttentionAction.OpenDeviceManager:
                ProcessHelper.StartShellExecute("devmgmt.msc");
                break;
            case NeedsAttentionAction.OpenSettings:
                window?.NavigateToPage(typeof(SettingsPage), "SettingsPage");
                break;
        }

        return new NeedsAttentionActionResult(true);
    }
}
