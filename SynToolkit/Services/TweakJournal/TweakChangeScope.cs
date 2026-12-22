#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;

namespace SynToolkit.Services.TweakJournal;

/// <summary>
/// Collects the registry values one tweak is about to change and journals them when the tweak ends.
/// Ambient per async flow via AsyncLocal; nested scopes share the parent's change list.
/// </summary>
public sealed class TweakChangeScope : IDisposable
{
    private static readonly AsyncLocal<TweakChangeScope?> Ambient = new();

    private readonly TweakJournalStore? _store;
    private readonly TweakChangeScope? _root;
    private readonly TweakChangeScope? _previous;
    private readonly List<RegistryChange> _changes;
    private readonly List<string> _notes;
    private readonly string _tweakKey;
    private readonly string _direction;
    private readonly Guid? _undoOfId;
    private string? _failureMessage;
    private volatile bool _restartedExplorer;
    private volatile bool _disposed;

    private TweakChangeScope(
        TweakJournalStore store,
        TweakChangeScope? parent,
        string tweakKey,
        string direction,
        Guid? undoOfId)
    {
        _store = parent is null ? store : null;
        _root = parent is null ? this : parent._root;
        _previous = parent;
        _changes = parent is null ? new List<RegistryChange>() : parent._changes;
        _notes = parent is null ? new List<string>() : parent._notes;
        _tweakKey = tweakKey;
        _direction = direction;
        _undoOfId = undoOfId;
    }

    public static bool IsActive => Current is not null;

    // Work that outlives the tweak still sees its ambient scope, but that scope has already been committed.
    private static TweakChangeScope? Current => Ambient.Value is { _root._disposed: false } scope ? scope : null;

    public static TweakChangeScope BeginScope(
        TweakJournalStore store,
        string tweakKey,
        string direction,
        Guid? undoOfId = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(tweakKey);
        ArgumentNullException.ThrowIfNull(direction);

        TweakChangeScope? parent = Current;
        TweakChangeScope scope = new(store, parent, tweakKey, direction, undoOfId);
        Ambient.Value = scope;
        return scope;
    }

    /// <summary>Records a value before it is written. Returns false when no scope is active.</summary>
    public static bool TryRecord(string keyPath, string? valueName, RegistryValueSnapshot before)
    {
        ArgumentNullException.ThrowIfNull(before);

        return TryAdd(new RegistryChange
        {
            KeyPath = keyPath,
            ValueName = valueName,
            Before = before
        });
    }

    /// <summary>Records that a whole key is about to be deleted. Returns false when no scope is active.</summary>
    public static bool TryRecordKeyDeletion(string keyPath)
    {
        return TryAdd(new RegistryChange
        {
            KeyPath = keyPath,
            KeyDeleted = true
        });
    }

    /// <summary>Records that a key is about to be created. Returns false when no scope is active.</summary>
    public static bool TryRecordKeyCreation(string keyPath)
    {
        return TryAdd(new RegistryChange
        {
            KeyPath = keyPath,
            KeyCreated = true
        });
    }

    /// <summary>
    /// Records a service before its first change in this scope; later changes to it are covered by that state.
    /// Returns false when no scope is active.
    /// </summary>
    public static bool TryRecordService(string serviceName, ServiceState before)
    {
        ArgumentNullException.ThrowIfNull(before);

        TweakChangeScope? scope = Current;
        if (scope is null)
        {
            return false;
        }

        lock (scope._changes)
        {
            if (!scope._changes.Exists(change => string.Equals(change.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase)))
            {
                scope._changes.Add(new RegistryChange { ServiceName = serviceName, ServiceBefore = before });
            }
        }

        return true;
    }

    /// <summary>Notes a change the journal cannot capture. Does nothing when no scope is active.</summary>
    public static void MarkUnjournaled(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);

        TweakChangeScope? scope = Current;
        if (scope is null)
        {
            return;
        }

        lock (scope._changes)
        {
            scope._notes.Add(reason);
        }
    }

    /// <summary>Notes that the tweak restarts Explorer. Does nothing when no scope is active.</summary>
    public static void MarkExplorerRestart()
    {
        if (Current?._root is { } root)
        {
            root._restartedExplorer = true;
        }
    }

    private static bool TryAdd(RegistryChange change)
    {
        TweakChangeScope? scope = Current;
        if (scope is null)
        {
            return false;
        }

        // A tweak may touch the registry from parallel work inside one scope, so the shared list is locked.
        lock (scope._changes)
        {
            scope._changes.Add(change);
        }

        return true;
    }

    public void Fail(string message)
    {
        ArgumentNullException.ThrowIfNull(message);

        // Only the root scope commits, so the failure must be recorded there.
        TweakChangeScope? root = _root;
        if (root is not null)
        {
            root._failureMessage = message;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = _previous;
        }

        // Child scopes never commit; the root writes the single journal entry.
        List<RegistryChange> changes;
        List<string> notes;
        lock (_changes)
        {
            changes = new List<RegistryChange>(_changes);
            notes = new List<string>(_notes);
        }

        if (_store is null || (changes.Count == 0 && notes.Count == 0))
        {
            return;
        }

        _store.Append(new JournalEntry
        {
            TweakKey = _tweakKey,
            Direction = _direction,
            Outcome = _failureMessage is null ? TweakOutcome.Completed : TweakOutcome.Failed,
            FailureMessage = _failureMessage,
            UndoOfId = _undoOfId,
            RestartedExplorer = _restartedExplorer,
            Changes = changes,
            UnjournaledNotes = notes
        });
    }
}
