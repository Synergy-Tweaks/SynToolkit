#nullable enable

using SynToolkit.Utils;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SynToolkit.Services.TweakJournal;

internal enum TweakUndoStatus
{
    Ready,

    /// <summary>The journal has no such entry, or it has been trimmed.</summary>
    NotFound,

    AlreadyUndone,

    /// <summary>
    /// The tweak also changed something the journal did not capture. Restoring only the captured half could
    /// destroy a tweak's own backup or leave its state inconsistent.
    /// </summary>
    NotRestorable,

    /// <summary>Another journaled change to the same values must be undone first.</summary>
    ChangedLater
}

/// <summary>
/// Restores journaled registry values. Every restore is itself journaled, so an undo can be undone.
/// </summary>
internal static class TweakJournalUndo
{
    public static TweakUndoStatus GetStatus(TweakJournalStore store, Guid entryId)
    {
        IReadOnlyList<JournalEntry> entries = store.GetEntries();
        JournalEntry? entry = entries.FirstOrDefault(candidate => candidate.Id == entryId);
        if (entry is null)
        {
            return TweakUndoStatus.NotFound;
        }

        List<JournalEntry> active = GetActiveEntries(entries, out HashSet<Guid> undone);
        if (undone.Contains(entryId))
        {
            return TweakUndoStatus.AlreadyUndone;
        }

        if (entry.UnjournaledNotes.Count > 0)
        {
            return TweakUndoStatus.NotRestorable;
        }

        // A failed attempt to undo this entry must not block the next attempt.
        HashSet<Guid> laterIds = entries
            .TakeWhile(candidate => candidate.Id != entryId)
            .Select(candidate => candidate.Id)
            .ToHashSet();
        bool changedLater = active
            .Where(later => laterIds.Contains(later.Id) && later.UndoOfId != entryId)
            .Any(later => Overlaps(entry.Changes, later.Changes));
        return changedLater ? TweakUndoStatus.ChangedLater : TweakUndoStatus.Ready;
    }

    public static void Undo(
        TweakJournalStore store,
        Guid entryId,
        IServiceRestorer? services = null,
        Action? restartExplorer = null)
    {
        ThrowUnlessReady(GetStatus(store, entryId));

        JournalEntry entry = store.GetEntries().First(candidate => candidate.Id == entryId);
        TweakJournalRuntime.Run(store, entry.TweakKey, "Undo", () =>
        {
            Restore(entry.Changes, services);
            RestartExplorerIf(entry.RestartedExplorer, restartExplorer);
        }, entryId);
    }

    public static TweakUndoStatus GetOriginalStatus(TweakJournalStore store, string tweakKey)
    {
        IReadOnlyList<JournalEntry> entries = store.GetEntries();
        List<JournalEntry> own = entries.Where(entry => entry.TweakKey == tweakKey).ToList();
        if (own.Count == 0)
        {
            return TweakUndoStatus.NotFound;
        }

        List<JournalEntry> active = GetActiveEntries(entries, out _);
        if (active.Any(entry => entry.TweakKey == tweakKey && entry.Direction == "RestoreOriginal"))
        {
            return TweakUndoStatus.AlreadyUndone;
        }

        if (own.Any(entry => entry.UnjournaledNotes.Count > 0))
        {
            return TweakUndoStatus.NotRestorable;
        }

        // Values shared with another tweak that is still applied belong to that tweak now.
        List<RegistryChange> changes = GetOriginalChanges(store, own);
        bool shared = active
            .Where(entry => entry.TweakKey != tweakKey)
            .Any(entry => Overlaps(changes, entry.Changes));
        return shared ? TweakUndoStatus.ChangedLater : TweakUndoStatus.Ready;
    }

    /// <summary>Returns everything the tweak touched to its state before SynToolkit first changed it.</summary>
    public static void RestoreOriginal(
        TweakJournalStore store,
        string tweakKey,
        IServiceRestorer? services = null,
        Action? restartExplorer = null)
    {
        ThrowUnlessReady(GetOriginalStatus(store, tweakKey));

        List<JournalEntry> own = store.GetEntries().Where(entry => entry.TweakKey == tweakKey).ToList();
        List<RegistryChange> changes = GetOriginalChanges(store, own);
        TweakJournalRuntime.Run(store, tweakKey, "RestoreOriginal", () =>
        {
            Restore(changes, services);
            RestartExplorerIf(own.Any(entry => entry.RestartedExplorer), restartExplorer);
        });
    }

    private static void RestartExplorerIf(bool needed, Action? restartExplorer)
    {
        if (needed)
        {
            (restartExplorer ?? CommandPromptHelper.RestartExplorer)();
        }
    }

    /// <summary>The latest change of each tweak that has not been undone or restored, newest first.</summary>
    public static IReadOnlyList<JournalEntry> GetLatestChangesInPlace(TweakJournalStore store) =>
        GetActiveEntries(store.GetEntries(), out _)
            .Where(entry => entry.UndoOfId is null)
            .DistinctBy(entry => entry.TweakKey)
            .Where(entry => entry.Direction != "RestoreOriginal")
            .ToList();

    // An undone entry and the undo that reverted it cancel out. Entries are newest first.
    private static List<JournalEntry> GetActiveEntries(IReadOnlyList<JournalEntry> entries, out HashSet<Guid> undone)
    {
        undone = new HashSet<Guid>();
        List<JournalEntry> active = new();
        foreach (JournalEntry entry in entries)
        {
            if (undone.Contains(entry.Id) || (entry.UndoOfId is Guid retried && undone.Contains(retried)))
            {
                continue;
            }

            if (entry.UndoOfId is Guid target && entry.Outcome == TweakOutcome.Completed)
            {
                undone.Add(target);
                continue;
            }

            active.Add(entry);
        }

        return active;
    }

    // The first change to each value or key describes its state before SynToolkit.
    private static List<RegistryChange> GetOriginalChanges(
        TweakJournalStore store,
        IEnumerable<JournalEntry> newestFirst)
    {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<RegistryChange> originals = new();
        foreach (RegistryChange change in newestFirst.Reverse().SelectMany(entry => entry.Changes))
        {
            bool isKey = change.KeyCreated || change.KeyDeleted;
            if (!seen.Add(isKey ? change.KeyPath : GetTarget(change)))
            {
                continue;
            }

            if (change.ServiceName is not null)
            {
                originals.Add(
                    store.TryGetOriginalService(change.ServiceName, out ServiceState? state) && state is not null
                        ? new RegistryChange { ServiceName = change.ServiceName, ServiceBefore = state }
                        : change);
                continue;
            }

            // The stored original also covers entries that were trimmed or made by another tweak.
            originals.Add(
                !isKey && store.TryGetOriginal(change.KeyPath, change.ValueName, out RegistryValueSnapshot? original)
                    && original is not null
                    ? new RegistryChange { KeyPath = change.KeyPath, ValueName = change.ValueName, Before = original }
                    : change);
        }

        return originals;
    }

    private static void Restore(IReadOnlyList<RegistryChange> changes, IServiceRestorer? services)
    {
        List<RegistryChange> serviceChanges = changes.Where(change => change.ServiceName is not null).ToList();
        if (serviceChanges.Count > 0 && services is null)
        {
            throw new InvalidOperationException("Service changes cannot be restored without a service restorer.");
        }

        foreach (RegistryChange change in changes.Reverse())
        {
            if (change.ServiceName is not null)
            {
                services!.RestoreConfiguration(change.ServiceName, change.ServiceBefore!); // Checked above; always recorded together.
            }
            else if (change.KeyDeleted)
            {
                RegistryHelper.CreateKey(change.KeyPath);
            }
            else if (change.KeyCreated)
            {
                // Anything still inside was put there by something else and must survive.
                RegistryHelper.DeleteKeyIfEmpty(change.KeyPath);
            }
            else if (change.Before.ToRawValue() is object value && change.Before.Kind is { } kind)
            {
                RegistryHelper.SetValue(change.KeyPath, change.ValueName, value, kind);
            }
            else
            {
                RegistryHelper.DeleteValue(change.KeyPath, change.ValueName ?? string.Empty);
            }
        }

        // A service cannot start while one it depends on is still disabled, so configure them all first.
        foreach (RegistryChange change in serviceChanges)
        {
            services!.RestoreRunState(change.ServiceName!, change.ServiceBefore!); // Same as above.
        }
    }

    private static bool Overlaps(IReadOnlyList<RegistryChange> changes, IReadOnlyList<RegistryChange> others)
    {
        HashSet<string> values = others
            .Where(IsValue)
            .Select(GetTarget)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> deletedKeys = others.Where(other => other.KeyDeleted).Select(other => other.KeyPath).ToList();

        return changes.Where(IsValue).Any(change =>
            values.Contains(GetTarget(change))
            || deletedKeys.Any(key => (change.KeyPath + "\\").StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase)));
    }

    // A service's startup type lives in its Start value, which some tweaks write directly.
    private static string GetTarget(RegistryChange change) =>
        change.ServiceName is null
            ? TweakJournalStore.BuildOriginalKey(change.KeyPath, change.ValueName)
            : TweakJournalStore.BuildOriginalKey(@"HKLM\SYSTEM\CurrentControlSet\Services\" + change.ServiceName, "Start");

    private static bool IsValue(RegistryChange change) => !change.KeyCreated && !change.KeyDeleted;

    private static void ThrowUnlessReady(TweakUndoStatus status)
    {
        if (status != TweakUndoStatus.Ready)
        {
            throw new InvalidOperationException($"This change cannot be undone: {status}.");
        }
    }
}
