#nullable enable

using Microsoft.Win32;
using SynToolkit.Services.TweakJournal;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace SynToolkit.SystemInformationTests;

internal static class TweakJournalTests
{
    public static void SnapshotRoundTripsEveryKind()
    {
        WithTemporaryDirectory(
            directory =>
            {
                string path = Path.Combine(directory, "tweak-journal.json");
                TweakJournalStore store = new(path);

                store.Append(
                    new JournalEntry
                    {
                        TweakKey = "RoundTrip",
                        Direction = "Enable",
                        Changes =
                        [
                            Change("HKLM\\Test", "Dword", RegistryValueSnapshot.FromRaw(true, RegistryValueKind.DWord, -1)),
                            Change("HKLM\\Test", "Qword", RegistryValueSnapshot.FromRaw(true, RegistryValueKind.QWord, long.MinValue)),
                            Change("HKLM\\Test", "Sz", RegistryValueSnapshot.FromRaw(true, RegistryValueKind.String, "plain")),
                            Change("HKLM\\Test", "Expand", RegistryValueSnapshot.FromRaw(true, RegistryValueKind.ExpandString, "%TEMP%")),
                            Change("HKLM\\Test", "Multi", RegistryValueSnapshot.FromRaw(true, RegistryValueKind.MultiString, new[] { "a", string.Empty, "c" })),
                            Change("HKLM\\Test", "Binary", RegistryValueSnapshot.FromRaw(true, RegistryValueKind.Binary, new byte[] { 0, 1, 255 })),
                            Change("HKLM\\Test", "EmptyBinary", RegistryValueSnapshot.FromRaw(true, RegistryValueKind.Binary, Array.Empty<byte>())),
                            Change("HKLM\\Test", "Missing", RegistryValueSnapshot.FromRaw(false, null, null))
                        ]
                    });

                TweakJournalStore reloaded = new(path);
                Equal(-1, (int)Raw(reloaded, "HKLM\\Test", "Dword")!, "0xFFFFFFFF must round-trip as -1.");
                Equal(long.MinValue, (long)Raw(reloaded, "HKLM\\Test", "Qword")!, "Negative QWORD must round-trip.");
                Equal("plain", (string)Raw(reloaded, "HKLM\\Test", "Sz")!, "REG_SZ must round-trip.");
                Equal("%TEMP%", (string)Raw(reloaded, "HKLM\\Test", "Expand")!, "REG_EXPAND_SZ must stay unexpanded.");
                True(
                    ((string[])Raw(reloaded, "HKLM\\Test", "Multi")!).SequenceEqual(["a", string.Empty, "c"]),
                    "REG_MULTI_SZ must keep empty entries.");
                True(
                    ((byte[])Raw(reloaded, "HKLM\\Test", "Binary")!).SequenceEqual(new byte[] { 0, 1, 255 }),
                    "REG_BINARY must round-trip bytes.");
                True(
                    ((byte[])Raw(reloaded, "HKLM\\Test", "EmptyBinary")!).Length == 0,
                    "An empty REG_BINARY must not become null.");
                Equal<object?>(null, Raw(reloaded, "HKLM\\Test", "Missing"), "A missing value must stay missing.");
                True(
                    !File.Exists(path + ".tmp"),
                    "An atomic save must not leave the temporary file behind.");
            });
    }

    public static void EntriesPersistWithMetadata()
    {
        WithTemporaryDirectory(
            directory =>
            {
                string path = Path.Combine(directory, "tweak-journal.json");
                TweakJournalStore store = new(path);
                Guid id = Guid.NewGuid();
                store.Append(
                    new JournalEntry
                    {
                        Id = id,
                        TweakKey = "Ubuntu",
                        Direction = "Disable",
                        Outcome = TweakOutcome.Failed,
                        FailureMessage = "service restart failed",
                        Changes = [Change("HKLM\\Test", "Value", RegistryValueSnapshot.FromRaw(false, null, null))]
                    });

                JournalEntry entry = new TweakJournalStore(path).GetEntries().Single();
                Equal(id, entry.Id, "Entry id must persist.");
                Equal("Ubuntu", entry.TweakKey, "Tweak key must persist.");
                Equal("Disable", entry.Direction, "Direction must persist.");
                Equal(TweakOutcome.Failed, entry.Outcome, "Outcome must persist.");
                Equal("service restart failed", entry.FailureMessage, "Failure message must persist.");
                Equal(1, entry.Changes.Count, "Changes must persist.");
            });
    }

    public static void CorruptFileIsBackedUp()
    {
        WithTemporaryDirectory(
            directory =>
            {
                string path = Path.Combine(directory, "tweak-journal.json");
                File.WriteAllText(path, "{ this is not json");

                TweakJournalStore store = new(path);

                Equal(0, store.GetEntries().Count, "A corrupt journal must start empty.");
                Equal("{ this is not json", File.ReadAllText(path), "Loading must not rewrite the corrupt file.");
                True(
                    Directory.GetFiles(directory, "tweak-journal.json.corrupt-*").Length == 1,
                    "A corrupt journal must be copied to a .corrupt-* file exactly once.");
            });
    }

    public static void FutureVersionIsBackedUp()
    {
        WithTemporaryDirectory(
            directory =>
            {
                string path = Path.Combine(directory, "tweak-journal.json");
                File.WriteAllText(path, "{\"Version\":2,\"Entries\":[]}");

                TweakJournalStore store = new(path);

                Equal(0, store.GetEntries().Count, "A future journal version must not be loaded.");
                True(
                    Directory.GetFiles(directory, "tweak-journal.json.corrupt-*").Length == 1,
                    "A future journal version must be backed up before starting fresh.");
                Equal("{\"Version\":2,\"Entries\":[]}", File.ReadAllText(path), "The future-version file must not be overwritten on load.");
            });
    }

    public static void TrimsOldestEntriesOnly()
    {
        WithTemporaryDirectory(
            directory =>
            {
                string path = Path.Combine(directory, "tweak-journal.json");
                TweakJournalStore store = new(path, maxEntries: 2);
                for (int index = 0; index < 3; index++)
                {
                    store.Append(
                        new JournalEntry
                        {
                            TweakKey = "Tweak" + index,
                            Direction = "Enable",
                            Changes = [Change("HKLM\\Trim" + index, "Value", RegistryValueSnapshot.FromRaw(false, null, null))]
                        });
                }

                IReadOnlyList<JournalEntry> entries = store.GetEntries();
                Equal(2, entries.Count, "Only maxEntries journal entries are kept.");
                Equal("Tweak2", entries[0].TweakKey, "Newest entry must be first.");
                Equal("Tweak1", entries[1].TweakKey, "Oldest entry must be trimmed.");
                True(store.TryGetOriginal("HKLM\\Trim0", "Value", out _), "Trimming entries must keep original values.");
            });
    }

    public static void FirstOriginalWins()
    {
        WithTemporaryDirectory(
            directory =>
            {
                TweakJournalStore store = new(Path.Combine(directory, "tweak-journal.json"));
                store.Append(
                    new JournalEntry
                    {
                        TweakKey = "First",
                        Direction = "Enable",
                        Changes = [Change("HKLM\\Test", "Value", RegistryValueSnapshot.FromRaw(true, RegistryValueKind.DWord, 1))]
                    });
                store.Append(
                    new JournalEntry
                    {
                        TweakKey = "Second",
                        Direction = "Enable",
                        Changes = [Change("HKLM\\Test", "VALUE", RegistryValueSnapshot.FromRaw(true, RegistryValueKind.DWord, 2))]
                    });

                True(store.TryGetOriginal("hklm\\test", "value", out RegistryValueSnapshot? original), "Original lookup must ignore case.");
                Equal(1, (int)original!.ToRawValue()!, "The first captured value must win.");
            });
    }

    public static void BaselineIsSetOnce()
    {
        WithTemporaryDirectory(
            directory =>
            {
                string path = Path.Combine(directory, "tweak-journal.json");
                TweakJournalStore store = new(path);
                True(
                    store.SetBaselineIfMissing(
                        new JournalBaseline
                        {
                            PlaybookLabel = "AME 11",
                            TweakStates = new Dictionary<string, bool>(StringComparer.Ordinal) { ["Ubuntu"] = true }
                        }),
                    "The first baseline must be stored.");
                True(
                    !store.SetBaselineIfMissing(new JournalBaseline { PlaybookLabel = "other" }),
                    "A second baseline must be rejected.");

                TweakJournalStore reloaded = new(path);
                True(reloaded.TryGetBaseline(out JournalBaseline? baseline), "The baseline must persist.");
                Equal("AME 11", baseline!.PlaybookLabel, "The stored baseline must be the first one.");
                Equal(true, baseline.TweakStates["Ubuntu"], "Baseline tweak states must persist.");
            });
    }

    public static void DefaultAndEmptyValueNamesAreTheSame()
    {
        WithTemporaryDirectory(
            directory =>
            {
                TweakJournalStore store = new(Path.Combine(directory, "tweak-journal.json"));
                store.Append(
                    new JournalEntry
                    {
                        TweakKey = "Names",
                        Direction = "Enable",
                        Changes =
                        [
                            Change("HKLM\\Test", null, RegistryValueSnapshot.FromRaw(true, RegistryValueKind.DWord, 1)),
                            Change("HKLM\\Test", string.Empty, RegistryValueSnapshot.FromRaw(true, RegistryValueKind.DWord, 2))
                        ]
                    });

                True(store.TryGetOriginal("HKLM\\Test", null, out RegistryValueSnapshot? defaultValue), "(Default) must be found.");
                True(store.TryGetOriginal("HKLM\\Test", string.Empty, out RegistryValueSnapshot? emptyValue), "The empty name must be found.");
                Equal(1, (int)defaultValue!.ToRawValue()!, "The first (Default) value must be kept.");
                Equal(1, (int)emptyValue!.ToRawValue()!, "Windows treats an empty name as (Default), so it must share the original.");
            });
    }

    public static void ScopeRecordsAcrossAwaitAndTaskRun()
    {
        WithTemporaryDirectory(
            directory =>
            {
                TweakJournalStore store = new(Path.Combine(directory, "tweak-journal.json"));

                Task.Run(
                    async () =>
                    {
                        using TweakChangeScope scope = TweakChangeScope.BeginScope(store, "Ubuntu", "Enable");
                        True(TweakChangeScope.TryRecord("HKLM\\Test", "BeforeAwait", Snapshot(3)), "A record before await must be captured.");
                        await Task.Yield();
                        True(
                            await Task.Run(() => TweakChangeScope.TryRecord("HKLM\\Test", "InsideTaskRun", Snapshot(4))),
                            "The scope must flow into Task.Run.");
                    }).GetAwaiter().GetResult();

                JournalEntry entry = store.GetEntries().Single();
                Equal(2, entry.Changes.Count, "Both recorded values must be journaled.");
                Equal("Ubuntu", entry.TweakKey, "The scope must remember its tweak key.");
                Equal(TweakOutcome.Completed, entry.Outcome, "A completed scope must be journaled as completed.");
            });
    }

    public static void RecordsWithoutScopeAreIgnored()
    {
        True(
            !TweakChangeScope.TryRecord("HKLM\\Test", "Value", Snapshot(5)),
            "Recording outside a scope must be ignored instead of throwing.");
    }

    public static void EmptyScopeWritesNothing()
    {
        WithTemporaryDirectory(
            directory =>
            {
                string path = Path.Combine(directory, "tweak-journal.json");
                TweakJournalStore store = new(path);
                using (TweakChangeScope.BeginScope(store, "Noop", "Enable"))
                {
                }

                True(!File.Exists(path), "An empty scope must not create the journal file.");
            });
    }

    public static void ParallelScopesStaySeparate()
    {
        WithTemporaryDirectory(
            directory =>
            {
                TweakJournalStore store = new(Path.Combine(directory, "tweak-journal.json"));
                Task.WhenAll(
                    Task.Run(() => RecordOne(store, "ParallelA", "HKLM\\A")),
                    Task.Run(() => RecordOne(store, "ParallelB", "HKLM\\B"))).GetAwaiter().GetResult();

                IReadOnlyList<JournalEntry> entries = store.GetEntries();
                Equal(2, entries.Count, "Each parallel scope must journal its own entry.");
                True(
                    entries.All(entry => entry.Changes.Count == 1 && entry.Changes[0].KeyPath == "HKLM\\" + entry.TweakKey.Substring("Parallel".Length)),
                    "Records must not leak between parallel scopes.");
            });
    }

    public static void FailedScopeRecordsPartialChanges()
    {
        WithTemporaryDirectory(
            directory =>
            {
                TweakJournalStore store = new(Path.Combine(directory, "tweak-journal.json"));
                using (TweakChangeScope scope = TweakChangeScope.BeginScope(store, "Ubuntu", "Enable"))
                {
                    TweakChangeScope.TryRecord("HKLM\\Test", "First", Snapshot(6));
                    scope.Fail("second write failed");
                }

                JournalEntry entry = store.GetEntries().Single();
                Equal(TweakOutcome.Failed, entry.Outcome, "Fail must mark the entry as failed.");
                Equal("second write failed", entry.FailureMessage, "Fail must keep the message.");
                Equal(1, entry.Changes.Count, "Values written before the failure must be kept.");
            });
    }

    public static void NestedScopesCommitOnce()
    {
        WithTemporaryDirectory(
            directory =>
            {
                TweakJournalStore store = new(Path.Combine(directory, "tweak-journal.json"));
                using (TweakChangeScope parent = TweakChangeScope.BeginScope(store, "Ubuntu", "Enable"))
                {
                    TweakChangeScope.TryRecord("HKLM\\Test", "Parent", Snapshot(7));
                    using (TweakChangeScope.BeginScope(store, "Ubuntu", "Enable"))
                    {
                        TweakChangeScope.TryRecord("HKLM\\Test", "Child", Snapshot(8));
                    }

                    Equal(0, store.GetEntries().Count, "A nested scope must not commit on its own.");
                }

                JournalEntry entry = store.GetEntries().Single();
                Equal(2, entry.Changes.Count, "The parent scope must journal both nested changes once.");
            });
    }

    public static void ConcurrentAppendsAreSerialized()
    {
        WithTemporaryDirectory(
            directory =>
            {
                string path = Path.Combine(directory, "tweak-journal.json");
                TweakJournalStore store = new(path, maxEntries: 100);
                Parallel.For(
                    0,
                    50,
                    index =>
                    {
                        store.Append(
                            new JournalEntry
                            {
                                TweakKey = "Concurrent" + index,
                                Direction = "Enable",
                                Changes = [Change("HKLM\\Concurrent" + index, "Value", Snapshot(index))]
                            });
                    });

                Equal(50, store.GetEntries().Count, "Concurrent appends must all be kept.");
                Equal(50, new TweakJournalStore(path, maxEntries: 100).GetEntries().Count, "The last concurrent save must be readable.");
            });
    }

    public static void ParallelRecordsInOneScopeAreAllKept()
    {
        WithTemporaryDirectory(
            directory =>
            {
                string path = Path.Combine(directory, "tweak-journal.json");
                TweakJournalStore store = new(path);
                using (TweakChangeScope scope = TweakChangeScope.BeginScope(store, "ParallelInside", "Enable"))
                {
                    Parallel.For(
                        0,
                        2000,
                        index => TweakChangeScope.TryRecord("HKLM\\Inside" + index, "Value", Snapshot(index)));
                }

                IReadOnlyList<JournalEntry> entries = store.GetEntries();
                Equal(1, entries.Count, "One scope commits one entry.");
                Equal(2000, entries[0].Changes.Count, "Records made in parallel inside one scope must all be kept.");
            });
    }

    private static void RecordOne(TweakJournalStore store, string tweakKey, string keyPath)
    {
        using TweakChangeScope scope = TweakChangeScope.BeginScope(store, tweakKey, "Enable");
        TweakChangeScope.TryRecord(keyPath, "Value", Snapshot(9));
    }

    private static RegistryChange Change(string keyPath, string? valueName, RegistryValueSnapshot before)
    {
        return new RegistryChange { KeyPath = keyPath, ValueName = valueName, Before = before };
    }

    private static RegistryValueSnapshot Snapshot(int value)
    {
        return RegistryValueSnapshot.FromRaw(true, RegistryValueKind.DWord, value);
    }

    private static object? Raw(TweakJournalStore store, string keyPath, string? valueName)
    {
        True(store.TryGetOriginal(keyPath, valueName, out RegistryValueSnapshot? snapshot), $"Expected a journaled original for '{valueName}'.");
        return snapshot!.ToRawValue();
    }

    private static void WithTemporaryDirectory(Action<string> assertion)
    {
        string directory = Path.Combine(Path.GetTempPath(), "SynToolkit-TweakJournalTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            assertion(directory);
        }
        finally
        {
            string resolvedDirectory = Path.GetFullPath(directory);
            string temporaryRoot = Path.GetFullPath(Path.GetTempPath());
            if (resolvedDirectory.StartsWith(temporaryRoot, StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(resolvedDirectory))
            {
                Directory.Delete(resolvedDirectory, recursive: true);
            }
        }
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{message} Expected '{expected}', got '{actual}'.");
        }
    }

    private static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
