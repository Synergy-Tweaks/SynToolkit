#nullable enable

namespace SynToolkit.Services.TweakJournal;

/// <summary>Configuration and run state of one Windows service, kept for later undo.</summary>
/// <param name="StartType">The numeric value of ServiceStartMode.</param>
public sealed record ServiceState(int StartType, bool DelayedAutoStart, bool WasRunning);

/// <summary>Applies journaled service states. Separate from ServiceHelper so undo can be tested safely.</summary>
internal interface IServiceRestorer
{
    void RestoreConfiguration(string serviceName, ServiceState state);

    void RestoreRunState(string serviceName, ServiceState state);
}
