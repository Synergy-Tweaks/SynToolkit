#nullable enable

using System.Threading.Tasks;

namespace SynToolkit.Commands.ConfigurationButtonsCommand
{
    /// <summary>Asks first; the dialog restarts the PC.</summary>
    public class RestartToBiosCommand : AsyncCommandBase
    {
        protected override Task ExecuteAsync(object? parameter)
        {
            App.ContentDialogCaller("restartToBios");
            return Task.CompletedTask;
        }
    }
}
