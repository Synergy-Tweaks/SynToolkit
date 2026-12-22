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

    public static void Undo(TweakJournalStore store, Guid entryId, Action? restartExplorer = null)
    {
        ThrowUnlessReady(GetStatus(store, entryId));

        JournalEntry entry = store.GetEntries().First(candidate => candidate.Id == entryId);
        TweakJournalRuntime.Run(store, entry.TweakKey, "Undo", () =>
        {
            Restore(entry.Changes);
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

        if (own.Any(entry => entry.UnjournaledNotes.Count > 0))
        {
            return TweakUndoStatus.NotRestorable;
        }

        // Values shared with another tweak that is still applied belong to that tweak now.
        List<RegistryChange> changes = GetOriginalChanges(store, own);
        bool shared = GetActiveEntries(entries, out _)
            .Where(entry => entry.TweakKey != tweakKey)
            .Any(entry => Overlaps(changes, entry.Changes));
        return shared ? TweakUndoStatus.ChangedLater : TweakUndoStatus.Ready;
    }

    /// <summary>Returns everything the tweak touched to its state before SynToolkit first changed it.</summary>
    public static void RestoreOriginal(TweakJournalStore store, string tweakKey, Action? restartExplorer = null)
    {
        ThrowUnlessReady(GetOriginalStatus(store, tweakKey));

        List<JournalEntry> own = store.GetEntries().Where(entry => entry.TweakKey == tweakKey).ToList();
        List<RegistryChange> changes = GetOriginalChanges(store, own);
        TweakJournalRuntime.Run(store, tweakKey, "RestoreOriginal", () =>
        {
            Restore(changes);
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
            string target = isKey
                ? change.KeyPath
                : TweakJournalStore.BuildOriginalKey(change.KeyPath, change.ValueName);
            if (!seen.Add(target))
            {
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

    private static void Restore(IReadOnlyList<RegistryChange> changes)
    {
        foreach (RegistryChange change in changes.Reverse())
        {
            if (change.KeyDeleted)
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
    }

    private static bool Overlaps(IReadOnlyList<RegistryChange> changes, IReadOnlyList<RegistryChange> others)
    {
        HashSet<string> values = others
            .Where(IsValue)
            .Select(other => TweakJournalStore.BuildOriginalKey(other.KeyPath, other.ValueName))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> deletedKeys = others.Where(other => other.KeyDeleted).Select(other => other.KeyPath).ToList();

        return changes.Where(IsValue).Any(change =>
            values.Contains(TweakJournalStore.BuildOriginalKey(change.KeyPath, change.ValueName))
            || deletedKeys.Any(key => (change.KeyPath + "\\").StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsValue(RegistryChange change) => !change.KeyCreated && !change.KeyDeleted;

    private static void ThrowUnlessReady(TweakUndoStatus status)
    {
        if (status != TweakUndoStatus.Ready)
        {
            throw new InvalidOperationException($"This change cannot be undone: {status}.");
        }
    }
}
