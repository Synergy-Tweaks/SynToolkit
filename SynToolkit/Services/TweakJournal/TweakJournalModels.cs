#nullable enable

using System;
using System.Collections.Generic;

namespace SynToolkit.Services.TweakJournal;

public enum TweakOutcome
{
    Completed,
    Failed
}

/// <summary>
/// One registry value, registry key or service captured immediately before it was changed.
/// </summary>
public sealed class RegistryChange
{
    public string KeyPath { get; set; } = string.Empty;

    /// <summary>Null means the (Default) value, as accepted by RegistryHelper.</summary>
    public string? ValueName { get; set; }

    public RegistryValueSnapshot Before { get; set; } = new();

    /// <summary>
    /// The key itself was deleted. Its values and subkeys are journaled as separate changes; Before is unused.
    /// </summary>
    public bool KeyDeleted { get; set; }

    /// <summary>The key did not exist and was created by the tweak. Before is unused.</summary>
    public bool KeyCreated { get; set; }

    /// <summary>Set when this change is to a service. KeyPath and Before are then unused.</summary>
    public string? ServiceName { get; set; }

    public ServiceState? ServiceBefore { get; set; }
}

public sealed class JournalEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;

    public string TweakKey { get; set; } = string.Empty;

    public string Direction { get; set; } = string.Empty;

    public TweakOutcome Outcome { get; set; } = TweakOutcome.Completed;

    public string? FailureMessage { get; set; }

    /// <summary>Set when this entry undid another one.</summary>
    public Guid? UndoOfId { get; set; }

    public List<RegistryChange> Changes { get; set; } = new();

    /// <summary>The tweak restarted Explorer to apply its changes, so undoing it must do the same.</summary>
    public bool RestartedExplorer { get; set; }

    /// <summary>Changes the tweak made that the journal could not capture and therefore blocks undo.</summary>
    public List<string> UnjournaledNotes { get; set; } = new();
}

public sealed class JournalBaseline
{
    public DateTimeOffset CapturedUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Supplied by the caller; the journal does not inspect the playbook itself.</summary>
    public string? PlaybookLabel { get; set; }

    public Dictionary<string, bool> TweakStates { get; set; } = new(StringComparer.Ordinal);
}

public sealed class JournalDocument
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    public List<JournalEntry> Entries { get; set; } = new();

    public Dictionary<string, RegistryValueSnapshot> OriginalValues { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, ServiceState> OriginalServices { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    public JournalBaseline? Baseline { get; set; }
}
