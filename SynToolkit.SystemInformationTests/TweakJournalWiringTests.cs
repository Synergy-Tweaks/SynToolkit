using Microsoft.Win32;
using SynToolkit.Services.TweakJournal;
using SynToolkit.Utils;

/// <summary>
/// Exercises RegistryHelper against the real registry, only below HKCU\Software\SynToolkitTests\{new guid}.
/// </summary>
internal static class TweakJournalWiringTests
{
    private const string TestRoot = @"Software\SynToolkitTests";

    public static void SetValueCapturesPreviousValue()
    {
        WithTestKey((store, key, raw) =>
        {
            raw.SetValue("Dword", unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord);
            raw.SetValue("Text", "%TEMP%\\before", RegistryValueKind.ExpandString);
            raw.SetValue(null, "default before", RegistryValueKind.String);

            TweakJournalRuntime.Run(store, "Set", "Enable", () =>
            {
                RegistryHelper.SetValue(key, "Dword", 5);
                RegistryHelper.SetValue(key, "Text", "after", RegistryValueKind.String);
                RegistryHelper.SetValue(key, "Missing", 1);
                RegistryHelper.SetValue(key, null, "default after");
            });

            JournalEntry entry = store.GetEntries().Single();
            Equal("Set", entry.TweakKey, "The entry must name the tweak.");
            Equal("Enable", entry.Direction, "The entry must name the direction.");
            Equal(4, entry.Changes.Count, "Every write must be captured.");
            Equal<object?>(-1, entry.Changes[0].Before.ToRawValue(), "DWORD before value.");
            Equal<object?>("%TEMP%\\before", entry.Changes[1].Before.ToRawValue(), "Text must not be expanded.");
            Equal<RegistryValueKind?>(RegistryValueKind.ExpandString, entry.Changes[1].Before.Kind, "Text kind.");
            Equal(false, entry.Changes[2].Before.Existed, "A new value did not exist before.");
            Equal<string?>(null, entry.Changes[3].ValueName, "The default value keeps a null name.");
            Equal<object?>("default before", entry.Changes[3].Before.ToRawValue(), "Default before value.");

            Equal<object?>(5, raw.GetValue("Dword"), "The new DWORD must be written.");
            Equal<object?>("after", raw.GetValue("Text"), "The new text must be written.");
            Equal<object?>(1, raw.GetValue("Missing"), "The new value must be written.");
            Equal<object?>("default after", raw.GetValue(null), "The new default must be written.");
        });
    }

    public static void DeletesAreCaptured()
    {
        WithTestKey((store, key, raw) =>
        {
            raw.SetValue("Value", "before", RegistryValueKind.String);
            raw.CreateSubKey("Child").Dispose();

            TweakJournalRuntime.Run(store, "Delete", "Disable", () =>
            {
                RegistryHelper.DeleteValue(key, "Value");
                RegistryHelper.DeleteValue(key, "NeverExisted");
                RegistryHelper.DeleteKey(key + @"\Child");
                RegistryHelper.DeleteKey(key + @"\NoSuchChild");
            });

            List<RegistryChange> changes = store.GetEntries().Single().Changes;
            Equal(3, changes.Count, "Deleting a missing key changes nothing and must not be journaled.");
            Equal<object?>("before", changes[0].Before.ToRawValue(), "Deleted value.");
            Equal(false, changes[1].Before.Existed, "Missing value.");
            Equal(true, changes[2].KeyDeleted, "Key deletion must be flagged.");
            Equal(false, store.TryGetOriginal(key + @"\Child", null, out _), "A deleted key has no restorable original.");
            Equal<object?>(null, raw.GetValue("Value"), "The value must be deleted.");
            using RegistryKey? child = raw.OpenSubKey("Child");
            Equal(true, child is null, "The key must be deleted.");
        });
    }

    public static void KeyDeletionSurvivesReload()
    {
        WithTestKey((store, key, raw) =>
        {
            raw.CreateSubKey("Child").Dispose();
            TweakJournalRuntime.Run(store, "Delete", "Disable", () =>
            {
                RegistryHelper.DeleteKey(key + @"\Child");
                TweakChangeScope.MarkUnjournaled("note");
            });

            JournalEntry reloaded = new TweakJournalStore(PathOf(store)).GetEntries().Single();
            Equal(true, reloaded.Changes.Single().KeyDeleted, "KeyDeleted must be persisted.");
            Equal("note", reloaded.UnjournaledNotes.Single(), "Notes must be persisted.");
        });
    }

    public static void WritesOutsideScopeAreNotJournaled()
    {
        WithTestKey((store, key, raw) =>
        {
            RegistryHelper.SetValue(key, "Value", 7);
            RegistryHelper.DeleteValue(key, "Other");

            Equal<object?>(7, raw.GetValue("Value"), "Writes outside a scope must still work.");
            Equal(false, File.Exists(PathOf(store)), "Writes outside a scope must not create a journal.");
        });
    }

    public static void HookKeepsUnsignedConversions()
    {
        WithTestKey((store, key, raw) =>
        {
            TweakJournalRuntime.Run(store, "Unsigned", "Enable", () =>
            {
                RegistryHelper.SetValue(key, "Uint", uint.MaxValue, RegistryValueKind.DWord);
                RegistryHelper.SetValue(key, "Ulong", ulong.MaxValue, RegistryValueKind.QWord);
            });

            Equal<object?>(-1, raw.GetValue("Uint"), "uint conversion.");
            Equal<object?>(-1L, raw.GetValue("Ulong"), "ulong conversion.");
        });
    }

    public static void BrokenJournalNeverBlocksTweak()
    {
        WithTestKey((_, key, raw) =>
        {
            // A directory at the journal path makes every save fail.
            string blocked = Path.Combine(Path.GetTempPath(), "SynToolkit-JournalBlocked-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(blocked);
            try
            {
                TweakJournalRuntime.Run(
                    new TweakJournalStore(blocked), "Blocked", "Enable", () => RegistryHelper.SetValue(key, "SaveFails", 1));
            }
            finally
            {
                Directory.Delete(blocked, recursive: true);
                File.Delete(blocked + ".tmp");
            }

            // An exclusively locked file makes opening the store fail.
            string locked = Path.GetTempFileName();
            try
            {
                using FileStream _lock = new(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                TweakJournalStore? store = TweakJournalRuntime.TryCreateStore(locked);
                Equal(true, store is null, "An unreadable journal must disable journaling.");
                TweakJournalRuntime.Run(store, "Locked", "Enable", () => RegistryHelper.SetValue(key, "OpenFails", 1));
            }
            finally
            {
                File.Delete(locked);
            }

            Equal<object?>(1, raw.GetValue("SaveFails"), "A failing save must not block the write.");
            Equal<object?>(1, raw.GetValue("OpenFails"), "A disabled journal must not block the write.");
        });
    }

    public static void TweakFailureIsJournaledAndRethrown()
    {
        WithTestKey((store, key, raw) =>
        {
            InvalidOperationException expected = new("tweak failed");
            Exception? actual = null;
            try
            {
                TweakJournalRuntime.Run(store, "Failing", "Enable", () =>
                {
                    RegistryHelper.SetValue(key, "Partial", 1);
                    throw expected;
                });
            }
            catch (Exception exception)
            {
                actual = exception;
            }

            Equal(true, ReferenceEquals(expected, actual), "The tweak's own exception must reach the caller.");
            JournalEntry entry = store.GetEntries().Single();
            Equal(TweakOutcome.Failed, entry.Outcome, "Outcome.");
            Equal<string?>("tweak failed", entry.FailureMessage, "Failure message.");
            Equal(1, entry.Changes.Count, "Partial changes must be kept.");
        });
    }

    public static void UnreadableValuesAreNotedNotGuessed()
    {
        WithTestKey((store, key, raw) =>
        {
            raw.SetValue("Exotic", new byte[] { 1, 2 }, RegistryValueKind.None);
            TweakJournalRuntime.Run(store, "Unreadable", "Enable", () =>
            {
                RegistryHelper.SetValue(key, "Exotic", 1);
                TweakJournalCapture.CaptureValueBeforeWrite(@"NOHIVE\Key", "Value");
            });

            JournalEntry entry = store.GetEntries().Single();
            Equal(0, entry.Changes.Count, "Unreadable values must never be journaled as absent.");
            Equal(2, entry.UnjournaledNotes.Count, "Each unreadable value must leave a note.");
            Equal(false, store.TryGetOriginal(key, "Exotic", out _), "Unreadable values have no original.");
        });
    }

    public static void ParallelWritesAreAllCaptured()
    {
        WithTestKey((store, key, raw) =>
        {
            TweakJournalRuntime.Run(store, "Parallel", "Enable", () =>
                Parallel.For(0, 200, index => RegistryHelper.SetValue(key, "Value" + index, index)));

            Equal(200, store.GetEntries().Single().Changes.Count, "Parallel writes must all be captured.");
            Equal(200, raw.ValueCount, "Parallel writes must all be written.");
        });
    }

    public static void WorkOutlivingTheScopeIsIgnored()
    {
        WithTestKey((store, key, raw) =>
        {
            using ManualResetEventSlim release = new();
            Task<bool>? late = null;
            TweakJournalRuntime.Run(store, "Late", "Enable", () =>
            {
                RegistryHelper.SetValue(key, "Value", 1);
                late = Task.Run(() =>
                {
                    release.Wait();
                    return TweakChangeScope.IsActive;
                });
            });
            release.Set();

            Equal(false, late!.GetAwaiter().GetResult(), "A committed scope must no longer be active.");
            Equal(1, store.GetEntries().Single().Changes.Count, "The committed entry must stay unchanged.");
        });
    }

    private static readonly Dictionary<TweakJournalStore, string> Paths = new();

    internal static string PathOf(TweakJournalStore store) => Paths[store];

    internal static void WithTestKey(Action<TweakJournalStore, string, RegistryKey> assertion)
    {
        string subKey = TestRoot + "\\" + Guid.NewGuid().ToString("N");
        using (RegistryKey? existing = Registry.CurrentUser.OpenSubKey(subKey))
        {
            Equal(true, existing is null, "The test key must not exist beforehand.");
        }

        string directory = Path.Combine(Path.GetTempPath(), "SynToolkit-TweakJournalWiring-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "tweak-journal.json");
        TweakJournalStore store = new(path);
        Paths[store] = path;
        try
        {
            using RegistryKey raw = Registry.CurrentUser.CreateSubKey(subKey);
            assertion(store, @"HKCU\" + subKey, raw);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
            RemoveEmptyTestRoot();
            Paths.Remove(store);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static void RemoveEmptyTestRoot()
    {
        using (RegistryKey? root = Registry.CurrentUser.OpenSubKey(TestRoot))
        {
            if (root is null || root.SubKeyCount > 0 || root.ValueCount > 0)
            {
                return;
            }
        }

        Registry.CurrentUser.DeleteSubKey(TestRoot, throwOnMissingSubKey: false);
    }

    internal static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{message} Expected '{expected}', got '{actual}'.");
        }
    }
}
