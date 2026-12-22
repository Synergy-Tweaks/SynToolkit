using Microsoft.Win32;
using SynToolkit.Services.TweakJournal;
using SynToolkit.Utils;
using static TweakJournalWiringTests;

/// <summary>Undo tests against the real registry, only below HKCU\Software\SynToolkitTests\{new guid}.</summary>
internal static class TweakJournalUndoTests
{
    public static void UndoRestoresEveryKind()
    {
        WithTestKey((store, key, raw) =>
        {
            raw.SetValue("Dword", -1, RegistryValueKind.DWord);
            raw.SetValue("Qword", -2L, RegistryValueKind.QWord);
            raw.SetValue("Expand", "%TEMP%", RegistryValueKind.ExpandString);
            raw.SetValue("Multi", new[] { "a", "b" }, RegistryValueKind.MultiString);
            raw.SetValue("Binary", new byte[] { 1, 0, 2 }, RegistryValueKind.Binary);
            raw.SetValue("Deleted", "keep me");
            raw.SetValue(null, "default");
            string before = Dump(raw);

            Apply(store, "Kinds", () =>
            {
                foreach (string name in new[] { "Dword", "Qword", "Expand", "Multi", "Binary", "New" })
                {
                    RegistryHelper.SetValue(key, name, "changed");
                }

                RegistryHelper.SetValue(key, "Dword", "changed twice");
                RegistryHelper.DeleteValue(key, "Deleted");
                RegistryHelper.SetValue(key, null, "changed");
            });
            Equal(false, before == Dump(raw), "The tweak must change the key.");

            TweakJournalUndo.Undo(store, Newest(store));
            Equal(before, Dump(raw), "Undo must restore every value and kind.");
        });
    }

    public static void UndoRestoresMissingDefaultValue()
    {
        WithTestKey((store, key, raw) =>
        {
            Apply(store, "Default", () => RegistryHelper.SetValue(key, null, "added"));
            TweakJournalUndo.Undo(store, Newest(store));
            Equal(0, raw.ValueCount, "A default value that did not exist must be removed.");
        });
    }

    public static void UndoRestoresDeletedTree()
    {
        WithTestKey((store, key, raw) =>
        {
            using (RegistryKey deep = raw.CreateSubKey(@"Menu\Command\Deep"))
            {
                deep.SetValue(null, "run.exe");
            }

            raw.CreateSubKey(@"Menu\Empty").Dispose();
            using (RegistryKey menu = raw.CreateSubKey("Menu"))
            {
                menu.SetValue("Icon", 3);
            }

            string before = Dump(raw);
            Apply(store, "Tree", () => RegistryHelper.DeleteKey(key + @"\Menu"));
            Equal(0, raw.SubKeyCount, "The tree must be deleted.");

            TweakJournalUndo.Undo(store, Newest(store));
            Equal(before, Dump(raw), "Undo must rebuild the whole tree, including empty keys.");
        });
    }

    public static void UndoRemovesOnlyCreatedKeys()
    {
        WithTestKey((store, key, raw) =>
        {
            Apply(store, "Clsid", () => RegistryHelper.SetValue(key + @"\Clsid\Server", "", ""));
            TweakJournalUndo.Undo(store, Newest(store));
            Equal(0, raw.SubKeyCount, "An empty leftover key could still change Windows behavior.");

            Apply(store, "Clsid", () => RegistryHelper.SetValue(key + @"\Clsid\Server", "", ""));
            using (RegistryKey clsid = raw.CreateSubKey("Clsid"))
            {
                clsid.SetValue("Foreign", 1);
            }

            TweakJournalUndo.Undo(store, Newest(store));
            using RegistryKey? kept = raw.OpenSubKey("Clsid");
            Equal<object?>(1, kept?.GetValue("Foreign"), "Data written by something else must survive.");
            Equal(0, kept!.SubKeyCount, "The tweak's own subkey must be removed.");
        });
    }

    public static void OriginalSurvivesKeyDeletion()
    {
        WithTestKey((store, key, raw) =>
        {
            // A playbook already created this key before SynToolkit ran.
            string server = key + @"\Server";
            using (RegistryKey existing = raw.CreateSubKey("Server"))
            {
                existing.SetValue(null, "playbook");
            }

            string before = Dump(raw);
            Apply(store, "Menu", () => RegistryHelper.DeleteKey(server));
            Apply(store, "Menu", () => RegistryHelper.SetValue(server, "", "tweak"));
            Apply(store, "Menu", () => RegistryHelper.SetValue(server, "Extra", 1));

            TweakJournalUndo.RestoreOriginal(store, "Menu");
            Equal(before, Dump(raw), "The state before SynToolkit must be restored.");
        });
    }

    public static void UndoIsOrderedAndReversible()
    {
        WithTestKey((store, key, raw) =>
        {
            raw.SetValue("Value", 1);
            Apply(store, "First", () => RegistryHelper.SetValue(key, "Value", 2));
            Guid first = Newest(store);
            Apply(store, "Second", () => RegistryHelper.SetValue(key, "VALUE", 3));
            Guid second = Newest(store);

            Status(TweakUndoStatus.ChangedLater, store, first);
            Throws(() => TweakJournalUndo.Undo(store, first));
            Equal<object?>(3, raw.GetValue("Value"), "A refused undo must change nothing.");

            TweakJournalUndo.Undo(store, second);
            Guid undo = Newest(store);
            Equal<object?>(2, raw.GetValue("Value"), "Undoing the second change.");
            Status(TweakUndoStatus.AlreadyUndone, store, second);
            Status(TweakUndoStatus.Ready, store, first);

            TweakJournalUndo.Undo(store, undo);
            Equal<object?>(3, raw.GetValue("Value"), "Undoing the undo must redo the change.");
            Status(TweakUndoStatus.Ready, store, second);
            Status(TweakUndoStatus.ChangedLater, store, first);

            TweakJournalUndo.Undo(store, second);
            TweakJournalUndo.Undo(store, first);
            Equal<object?>(1, raw.GetValue("Value"), "Undoing both changes.");
            Status(TweakUndoStatus.NotFound, store, Guid.NewGuid());
        });
    }

    public static void LaterKeyDeletionBlocksUndo()
    {
        WithTestKey((store, key, raw) =>
        {
            using (RegistryKey child = raw.CreateSubKey("Child"))
            {
                child.SetValue("Value", 1);
            }

            Apply(store, "Value", () => RegistryHelper.DeleteValue(key + @"\Child", "Value"));
            Guid value = Newest(store);
            Apply(store, "Key", () => RegistryHelper.DeleteKey(key + @"\Child"));
            Status(TweakUndoStatus.ChangedLater, store, value);
        });
    }

    public static void PartiallyJournaledTweaksAreRefused()
    {
        WithTestKey((store, key, raw) =>
        {
            Apply(store, "Service", () =>
            {
                RegistryHelper.SetValue(key, "Backup", "needed");
                TweakChangeScope.MarkUnjournaled("service startup type: Test");
            });

            Status(TweakUndoStatus.NotRestorable, store, Newest(store));
            Throws(() => TweakJournalUndo.Undo(store, Newest(store)));
            Throws(() => TweakJournalUndo.RestoreOriginal(store, "Service"));
            Equal<object?>("needed", raw.GetValue("Backup"), "A refused undo must not touch the tweak's backup.");
        });
    }

    public static void ExternalCommandsAreNoted()
    {
        WithTestKey((store, key, raw) =>
        {
            Apply(store, "Command", () => CommandPromptHelper.RunProcessResult("cmd.exe", ["/d", "/c", "exit 0"]));
            Equal(1, store.GetEntries().Single().UnjournaledNotes.Count, "External commands must block undo.");
        });
    }

    public static void OriginalsSharedWithAnotherTweakAreRefused()
    {
        WithTestKey((store, key, raw) =>
        {
            raw.SetValue("Shared", 1);
            Apply(store, "A", () => RegistryHelper.SetValue(key, "Shared", 2));
            Apply(store, "B", () => RegistryHelper.SetValue(key, "Shared", 3));
            Equal(TweakUndoStatus.ChangedLater, TweakJournalUndo.GetOriginalStatus(store, "A"), "B still owns the value.");

            TweakJournalUndo.Undo(store, Newest(store));
            TweakJournalUndo.RestoreOriginal(store, "A");
            Equal<object?>(1, raw.GetValue("Shared"), "The original must be restored once B is undone.");
        });
    }

    public static void FailedUndoCanBeRetried()
    {
        WithTestKey((store, key, raw) =>
        {
            raw.SetValue("Value", 1);
            Apply(store, "Retry", () => RegistryHelper.SetValue(key, "Value", 2));
            Guid entry = Newest(store);
            Throws(() => TweakJournalRuntime.Run(store, "Retry", "Undo", () =>
            {
                RegistryHelper.SetValue(key, "Value", 9);
                throw new InvalidOperationException("interrupted");
            }, entry));

            Status(TweakUndoStatus.Ready, new TweakJournalStore(PathOf(store)), entry);
            TweakJournalUndo.Undo(store, entry);
            Equal<object?>(1, raw.GetValue("Value"), "The retry must restore the value.");
            Status(TweakUndoStatus.AlreadyUndone, new TweakJournalStore(PathOf(store)), entry);
        });
    }

    public static void UndoRestartsExplorerOnlyWhenTheTweakDid()
    {
        WithTestKey((store, key, raw) =>
        {
            int restarts = 0;
            void Restart()
            {
                restarts++;
                TweakChangeScope.MarkExplorerRestart();
            }

            Apply(store, "Plain", () => RegistryHelper.SetValue(key, "Plain", 1));
            TweakJournalUndo.Undo(store, Newest(store), restartExplorer: Restart);
            Equal(0, restarts, "A tweak that left Explorer alone must be undone the same way.");

            Apply(store, "Shell", () =>
            {
                RegistryHelper.SetValue(key, "Shell", 1);
                TweakChangeScope.MarkExplorerRestart();
            });
            Guid shell = Newest(store);
            TweakJournalUndo.Undo(new TweakJournalStore(PathOf(store)), shell, restartExplorer: Restart);
            Equal(1, restarts, "The Explorer restart must be remembered after a reload.");

            Apply(store, "Shell", () => RegistryHelper.SetValue(key, "Shell", 2));
            TweakJournalUndo.RestoreOriginal(store, "Shell", restartExplorer: Restart);
            Equal(2, restarts, "Restoring the original must restart Explorer too.");
        });
    }

    public static void LatestChangesInPlaceSkipUndoneOnes()
    {
        WithTestKey((store, key, raw) =>
        {
            void Set(string tweak, int value) =>
                Apply(store, tweak, () => RegistryHelper.SetValue(key, tweak, value));
            string Latest() => string.Join(",", TweakJournalUndo.GetLatestChangesInPlace(store).Select(entry => entry.TweakKey));

            Set("A", 1);
            Guid firstA = Newest(store);
            Set("A", 2);
            Set("B", 1);
            Equal("B,A", Latest(), "Each tweak must be listed once, newest first.");

            TweakJournalUndo.Undo(store, Newest(store));
            Equal("A", Latest(), "An undone tweak must not be listed.");

            TweakJournalUndo.Undo(store, store.GetEntries().First(entry => entry.TweakKey == "A").Id);
            Equal(firstA, TweakJournalUndo.GetLatestChangesInPlace(store).Single().Id, "Undoing one change must reveal the one before it.");

            TweakJournalUndo.RestoreOriginal(store, "A");
            Equal(string.Empty, Latest(), "A restored tweak must not be listed.");
        });
    }

    public static void ServicesAreConfiguredBeforeTheyStart()
    {
        WithTestKey((store, key, raw) =>
        {
            FakeServices services = new();
            ServiceState parent = new(2, DelayedAutoStart: true, WasRunning: true);
            ServiceState child = new(3, DelayedAutoStart: false, WasRunning: false);
            Apply(store, "Services", () =>
            {
                TweakChangeScope.TryRecordService("Parent", parent);
                TweakChangeScope.TryRecordService("PARENT", new ServiceState(4, false, false));
                RegistryHelper.SetValue(key, "State", 0);
                TweakChangeScope.TryRecordService("Child", child);
            });

            Equal(3, store.GetEntries().Single().Changes.Count, "Only a service's first state in a scope matters.");
            TweakJournalUndo.Undo(new TweakJournalStore(PathOf(store)), Newest(store), services);
            Equal(
                $"config Child {child};config Parent {parent};run Parent {parent};run Child {child}",
                string.Join(";", services.Calls),
                "Every service must be configured before any is started, after a reload too.");
            Equal(0, raw.ValueCount, "Registry changes in the same entry must be undone as well.");
        });
    }

    public static void ServiceOriginalsAreKept()
    {
        WithTestKey((store, key, raw) =>
        {
            ServiceState original = new(3, false, true);
            Apply(store, "Service", () => TweakChangeScope.TryRecordService("Svc", original));
            Apply(store, "Service", () => TweakChangeScope.TryRecordService("Svc", new ServiceState(4, false, false)));

            FakeServices services = new();
            TweakJournalUndo.RestoreOriginal(new TweakJournalStore(PathOf(store)), "Service", services);
            Equal($"config Svc {original};run Svc {original}", string.Join(";", services.Calls), "The first state must be restored once.");
        });
    }

    public static void ServiceConflictsBlockUndo()
    {
        WithTestKey((store, key, raw) =>
        {
            Apply(store, "First", () => TweakChangeScope.TryRecordService("Svc", new ServiceState(2, false, true)));
            Guid first = Newest(store);
            Apply(store, "Second", () => TweakChangeScope.TryRecordService("SVC", new ServiceState(4, false, false)));
            Status(TweakUndoStatus.ChangedLater, store, first);
            Status(TweakUndoStatus.Ready, store, Newest(store));

            Apply(store, "Start value", () => TweakChangeScope.TryRecord(
                @"HKLM\SYSTEM\CurrentControlSet\Services\Svc", "Start", RegistryValueSnapshot.FromRaw(true, RegistryValueKind.DWord, 3)));
            Status(TweakUndoStatus.ChangedLater, store, store.GetEntries()[1].Id);
        });
    }

    public static void ServiceUndoNeedsARestorer()
    {
        WithTestKey((store, key, raw) =>
        {
            Apply(store, "Service", () =>
            {
                RegistryHelper.SetValue(key, "Backup", 1);
                TweakChangeScope.TryRecordService("Svc", new ServiceState(2, false, true));
            });
            Throws(() => TweakJournalUndo.Undo(store, Newest(store)));
            Equal<object?>(1, raw.GetValue("Backup"), "Nothing may be restored when services cannot be.");
        });
    }

    private sealed class FakeServices : IServiceRestorer
    {
        public List<string> Calls { get; } = new();

        public void RestoreConfiguration(string serviceName, ServiceState state) => Calls.Add($"config {serviceName} {state}");

        public void RestoreRunState(string serviceName, ServiceState state) => Calls.Add($"run {serviceName} {state}");
    }

    private static void Apply(TweakJournalStore store, string tweak, Action apply)
    {
        TweakJournalRuntime.Run(store, tweak, "Enable", apply);
    }

    private static Guid Newest(TweakJournalStore store) => store.GetEntries()[0].Id;

    private static void Status(TweakUndoStatus expected, TweakJournalStore store, Guid entry)
    {
        Equal(expected, TweakJournalUndo.GetStatus(store, entry), "Undo status.");
    }

    private static void Throws(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        throw new Exception("Expected the operation to be refused.");
    }

    private static string Dump(RegistryKey key)
    {
        IEnumerable<string> values = key.GetValueNames().Order(StringComparer.Ordinal).Select(name =>
        {
            object? value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            string text = value is System.Collections.IEnumerable list and not string
                ? string.Join(",", list.Cast<object>())
                : $"{value}";
            return $"{name}={key.GetValueKind(name)}:{text}";
        });
        IEnumerable<string> children = key.GetSubKeyNames().Order(StringComparer.Ordinal).Select(name =>
        {
            using RegistryKey child = key.OpenSubKey(name)!;
            return $"{name}{{{Dump(child)}}}";
        });
        return string.Join(";", values.Concat(children));
    }
}
