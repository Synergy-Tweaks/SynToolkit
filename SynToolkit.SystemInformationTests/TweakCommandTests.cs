using Microsoft.Win32;
using SynToolkit.Services.Bcd;
using SynToolkit.Services.Network;
using SynToolkit.Services.TweakJournal;
using SynToolkit.Utils;

/// <summary>
/// Covers tweaks that reported success without changing anything. Commands here only print text,
/// and registry writes stay below HKCU\Software\SynToolkitTests\{new guid}.
/// </summary>
internal static class TweakCommandTests
{
    public static void QuotedPowerShellCommandsRun()
    {
        string output = CommandPromptHelper.RunCommand(
            "powershell.exe -NoProfile -Command \"1..3 | ForEach-Object { $value = $_ * 2; 'item ' + $value }\"");
        Equal("item 2|item 4|item 6", string.Join('|', output.Split('\n').Select(line => line.Trim())), "Pipeline output.");
    }

    public static void QuotedCommandsReachTheProgramUnchanged()
    {
        Equal(
            "/d /s /c \"tool.exe \"C:\\Program Files\\a.txt\"\"",
            CommandPromptHelper.BuildCmdArguments("tool.exe \"C:\\Program Files\\a.txt\""),
            "Inner quotes must not be escaped.");
        Equal("a  b & c", CommandPromptHelper.RunCommand("powershell.exe -NoProfile -Command \"'a  b & c'\""), "Quoted text.");
    }

    public static void ImodStartupTaskQuotesTheProgramPath()
    {
        string[] arguments = XhciImodStartupTask.BuildCreateArguments(@"C:\Program Files\Synergy\SynToolkit\SynToolkit.exe");
        Equal(
            "\"C:\\Program Files\\Synergy\\SynToolkit\\SynToolkit.exe\" --apply-imod",
            arguments[Array.IndexOf(arguments, "/TR") + 1],
            "The task command.");
    }

    public static void DynamicTickElementIsBoolean() =>
        Equal(BcdElementValueKind.Boolean, BcdContract.GetValueKind(WellKnownElementTypes.DisableDynamicTick), "Element kind.");

    public static void TcpAckSettingsChangeOnlyRequestedAdapters()
    {
        string subKey = $@"Software\SynToolkitTests\{Guid.NewGuid()}";
        string journalPath = Path.Combine(Path.GetTempPath(), "SynToolkit-tests", Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using RegistryKey root = Registry.CurrentUser.CreateSubKey(subKey);
            using RegistryKey first = root.CreateSubKey("{aaaa}");
            using RegistryKey second = root.CreateSubKey("{bbbb}");
            first.SetValue("TcpAckFrequency", 2, RegistryValueKind.DWord);

            TcpAckSettings settings = new($@"HKCU\{subKey}");
            TweakJournalStore store = new(journalPath);
            Equal(false, settings.IsAppliedToAnyAdapter(), "Nothing is applied yet.");
            Equal(0, settings.Apply(["{cccc}"]), "An adapter without TCP settings is skipped.");

            int changed = 0;
            TweakJournalRuntime.Run(store, "NetworkLatency", "Enable", () => changed = settings.Apply(["{AAAA}", "{cccc}"]));
            Equal(1, changed, "Adapter names ignore case.");
            Equal<object?>(1, first.GetValue("TcpAckFrequency"), "Acknowledgement frequency.");
            Equal<object?>(0, first.GetValue("TcpDelAckTicks"), "Delayed acknowledgement ticks.");
            Equal(0, second.ValueCount, "Other adapters stay untouched.");
            Equal(true, settings.IsAppliedToAnyAdapter(), "One adapter is enough.");

            JournalEntry entry = store.GetEntries().Single();
            Equal(2, entry.Changes.Count, "Both values can be undone.");
            Equal<object?>(2, entry.Changes[0].Before.ToRawValue(), "The user's own value is remembered.");

            settings.Remove();
            Equal(0, first.ValueCount, "Removing restores the Windows default.");
            Equal(false, settings.IsAppliedToAnyAdapter(), "Nothing is applied after removing.");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
            File.Delete(journalPath);
        }
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{message} Expected <{expected}>, actual <{actual}>.");
        }
    }
}
