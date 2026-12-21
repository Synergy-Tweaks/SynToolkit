#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;

namespace SynToolkit.Services.TweakJournal;

/// <summary>
/// Collects registry values touched by one tweak so T15 can journal them after the fact.
/// Ambient per async flow via AsyncLocal; nested scopes share the parent's change list.
/// </summary>
public sealed class TweakChangeScope : IDisposable
{
    private static readonly AsyncLocal<TweakChangeScope?> Ambient = new();

    private readonly TweakJournalStore? _store;
    private readonly TweakChangeScope? _root;
    private readonly TweakChangeScope? _previous;
    private readonly List<RegistryChange> _changes;
    private readonly string _tweakKey;
    private readonly string _direction;
    private string? _failureMessage;
    private bool _disposed;

    private TweakChangeScope(
        TweakJournalStore store,
        TweakChangeScope? parent,
        string tweakKey,
        string direction)
    {
        _store = parent is null ? store : null;
        _root = parent is null ? this : parent._root;
        _previous = parent;
        _changes = parent is null ? new List<RegistryChange>() : parent._changes;
        _tweakKey = tweakKey;
        _direction = direction;
    }

    public static TweakChangeScope BeginScope(TweakJournalStore store, string tweakKey, string direction)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(tweakKey);
        ArgumentNullException.ThrowIfNull(direction);

        TweakChangeScope? parent = Ambient.Value;
        TweakChangeScope scope = new(store, parent, tweakKey, direction);
        Ambient.Value = scope;
        return scope;
    }

    /// <summary>Records a value before it is written. Returns false when no scope is active.</summary>
    public static bool TryRecord(string keyPath, string? valueName, RegistryValueSnapshot before)
    {
        ArgumentNullException.ThrowIfNull(before);

        TweakChangeScope? scope = Ambient.Value;
        if (scope is null)
        {
            return false;
        }

        // A tweak may touch the registry from parallel work inside one scope, so the shared list is locked.
        lock (scope._changes)
        {
            scope._changes.Add(new RegistryChange
            {
                KeyPath = keyPath,
                ValueName = valueName,
                Before = before
            });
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
        lock (_changes)
        {
            changes = new List<RegistryChange>(_changes);
        }

        if (_store is null || changes.Count == 0)
        {
            return;
        }

        _store.Append(new JournalEntry
        {
            TweakKey = _tweakKey,
            Direction = _direction,
            Outcome = _failureMessage is null ? TweakOutcome.Completed : TweakOutcome.Failed,
            FailureMessage = _failureMessage,
            Changes = changes
        });
    }
}
