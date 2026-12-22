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
/// One registry value captured immediately before it was written.
/// </summary>
public sealed class RegistryChange
{
    public string KeyPath { get; set; } = string.Empty;

    /// <summary>Null means the (Default) value, as accepted by RegistryHelper.</summary>
    public string? ValueName { get; set; }

    public RegistryValueSnapshot Before { get; set; } = new();

    /// <summary>The whole key was deleted. Its contents are not captured, so Before is unused.</summary>
    public bool KeyDeleted { get; set; }
}

public sealed class JournalEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;

    public string TweakKey { get; set; } = string.Empty;

    public string Direction { get; set; } = string.Empty;

    public TweakOutcome Outcome { get; set; } = TweakOutcome.Completed;

    public string? FailureMessage { get; set; }

    public List<RegistryChange> Changes { get; set; } = new();

    /// <summary>Changes the tweak made that the journal could not capture and undo cannot restore.</summary>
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

    public JournalBaseline? Baseline { get; set; }
}
