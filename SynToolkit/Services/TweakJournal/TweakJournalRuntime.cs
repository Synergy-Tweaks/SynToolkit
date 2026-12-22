#nullable enable

using System;
using System.Threading;

namespace SynToolkit.Services.TweakJournal;

/// <summary>
/// Runs a tweak while journaling its registry writes. Journal failures are logged and never reach the
/// caller; exceptions from the tweak itself always do.
/// </summary>
internal static class TweakJournalRuntime
{
    // Created on first use so a broken journal file can never affect app startup.
    private static readonly Lazy<TweakJournalStore?> DefaultStore = new(
        () => TryCreateStore(TweakJournalStore.DefaultJournalPath()),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The user's journal, or null when it cannot be opened.</summary>
    public static TweakJournalStore? Store => DefaultStore.Value;

    public static void Run(string tweakKey, string direction, Action apply)
    {
        Run(DefaultStore.Value, tweakKey, direction, apply);
    }

    internal static void Run(
        TweakJournalStore? store,
        string tweakKey,
        string direction,
        Action apply,
        Guid? undoOfId = null)
    {
        TweakChangeScope? scope = TryBeginScope(store, tweakKey, direction, undoOfId);
        try
        {
            apply();
        }
        catch (Exception exception)
        {
            scope?.Fail(exception.Message);
            throw;
        }
        finally
        {
            TryCommit(scope, tweakKey);
        }
    }

    /// <summary>Returns null when the journal cannot be opened, which disables journaling.</summary>
    internal static TweakJournalStore? TryCreateStore(string journalPath)
    {
        try
        {
            return new TweakJournalStore(journalPath);
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, "[TWEAKJOURNAL] Unable to open the journal. Tweaks will not be journaled.");
            return null;
        }
    }

    private static TweakChangeScope? TryBeginScope(
        TweakJournalStore? store,
        string tweakKey,
        string direction,
        Guid? undoOfId)
    {
        if (store is null)
        {
            return null;
        }

        try
        {
            return TweakChangeScope.BeginScope(store, tweakKey, direction, undoOfId);
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, $"[TWEAKJOURNAL] Unable to start journaling {tweakKey}.");
            return null;
        }
    }

    private static void TryCommit(TweakChangeScope? scope, string tweakKey)
    {
        try
        {
            scope?.Dispose();
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, $"[TWEAKJOURNAL] Unable to save the journal entry for {tweakKey}.");
        }
    }
}
