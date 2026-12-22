#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using SynToolkit.Services.TweakJournal;
using SynToolkit.Utils;

namespace SynToolkit.ViewModels
{
    /// <summary>Lists journaled tweak changes, newest first, and undoes them.</summary>
    public partial class TweakHistoryViewModel : ObservableObject
    {
        private const int CollapsedCount = 5;
        private const int MaximumCount = 100;
        private const int CompactCount = 3;

        private readonly Dictionary<string, ConfigurationItemViewModel> _toggles;
        private readonly Dictionary<string, MultiOptionConfigurationItemViewModel> _multiOptions;
        private bool _showAll;

        public TweakHistoryViewModel(
            IEnumerable<ConfigurationItemViewModel> toggles,
            IEnumerable<MultiOptionConfigurationItemViewModel> multiOptions)
        {
            _toggles = toggles.ToDictionary(item => item.Key);
            _multiOptions = multiOptions.ToDictionary(item => item.Key);
        }

        public ObservableCollection<TweakHistoryRow> Rows { get; } = new();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanInteract))]
        public partial bool IsBusy { get; set; }

        [ObservableProperty]
        public partial bool HasMore { get; set; }

        [ObservableProperty]
        public partial string EmptyText { get; set; } = string.Empty;

        [ObservableProperty]
        public partial bool IsStatusOpen { get; set; }

        [ObservableProperty]
        public partial string StatusMessage { get; set; } = string.Empty;

        [ObservableProperty]
        public partial InfoBarSeverity StatusSeverity { get; set; } = InfoBarSeverity.Informational;

        public bool CanInteract => !IsBusy;

        /// <summary>Shows the latest change of each tweak that is still in place, with undo as the single action.</summary>
        public bool IsCompact { get; set; }

        public async Task LoadAsync()
        {
            int limit = IsCompact ? CompactCount : _showAll ? MaximumCount : CollapsedCount;
            (List<Item> items, int total, bool available) = await Task.Run(() => ReadItems(limit, IsCompact));

            Rows.Clear();
            foreach (Item item in items)
            {
                Rows.Add(CreateRow(item));
            }

            HasMore = !IsCompact && !_showAll && total > items.Count;
            EmptyText = !available
                ? Text("TweakHistory_Unavailable")
                : total == 0 ? Text("TweakHistory_Empty") : string.Empty;
        }

        [RelayCommand]
        private Task ShowAllAsync()
        {
            _showAll = true;
            return LoadAsync();
        }

        public Task UndoAsync(TweakHistoryRow row) =>
            ApplyAsync(row, "TweakHistory_UndoSuccess", store => TweakJournalUndo.Undo(store, row.EntryId, new ServiceRestorer()));

        public Task RestoreOriginalAsync(TweakHistoryRow row) =>
            ApplyAsync(row, "TweakHistory_OriginalSuccess", store => TweakJournalUndo.RestoreOriginal(store, row.TweakKey, new ServiceRestorer()));

        private async Task ApplyAsync(TweakHistoryRow row, string successKey, Action<TweakJournalStore> apply)
        {
            if (TweakJournalRuntime.Store is not TweakJournalStore store)
            {
                return;
            }

            try
            {
                await Task.Run(() => apply(store));
                ShowStatus(Format(successKey, row.Title), InfoBarSeverity.Success);
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, $"Unable to undo {row.TweakKey}.");
                ShowStatus($"{Format("TweakHistory_UndoFailed", row.Title)} {exception.Message}", InfoBarSeverity.Error);
            }

            await RefreshTweakAsync(row.TweakKey);
            await LoadAsync();
        }

        // Every other page shows the same shared item, so its switch must follow the registry.
        private async Task RefreshTweakAsync(string tweakKey)
        {
            if (_toggles.TryGetValue(tweakKey, out ConfigurationItemViewModel? toggle))
            {
                await toggle.RefreshCurrentSettingAsync();
            }
            else if (_multiOptions.TryGetValue(tweakKey, out MultiOptionConfigurationItemViewModel? multiOption))
            {
                await multiOption.RefreshCurrentSettingAsync();
            }
        }

        private static (List<Item> Items, int Total, bool Available) ReadItems(int limit, bool compact)
        {
            if (TweakJournalRuntime.Store is not TweakJournalStore store)
            {
                return (new List<Item>(), 0, false);
            }

            if (compact)
            {
                List<Item> latest = TweakJournalUndo.GetLatestChangesInPlace(store)
                    .Take(limit)
                    .Select(entry => new Item(entry, TweakJournalUndo.GetStatus(store, entry.Id), false))
                    .ToList();
                return (latest, latest.Count, true);
            }

            IReadOnlyList<JournalEntry> entries = store.GetEntries();
            HashSet<string> seen = new();
            List<Item> items = new();
            foreach (JournalEntry entry in entries.Take(limit))
            {
                // Offered once per tweak, and only where it does more than undoing the single change.
                bool canRestoreOriginal = seen.Add(entry.TweakKey)
                    && entry.Direction != "RestoreOriginal"
                    && entries.Count(other => other.TweakKey == entry.TweakKey) > 1
                    && TweakJournalUndo.GetOriginalStatus(store, entry.TweakKey) == TweakUndoStatus.Ready;
                items.Add(new Item(entry, TweakJournalUndo.GetStatus(store, entry.Id), canRestoreOriginal));
            }

            return (items, entries.Count, true);
        }

        private TweakHistoryRow CreateRow(Item item)
        {
            JournalEntry entry = item.Entry;
            List<string> details = new()
            {
                $"{DescribeAction(entry)} · {entry.TimestampUtc.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)}"
            };
            if (entry.Outcome == TweakOutcome.Failed)
            {
                details.Add(Text("TweakHistory_Failed"));
            }

            string reason = item.Status switch
            {
                TweakUndoStatus.AlreadyUndone => Text("TweakHistory_AlreadyUndone"),
                TweakUndoStatus.NotRestorable => Text("TweakHistory_NotRestorable"),
                TweakUndoStatus.ChangedLater => Text("TweakHistory_ChangedLater"),
                _ => string.Empty
            };
            if (reason.Length > 0)
            {
                details.Add(reason);
            }

            return new TweakHistoryRow(
                entry.Id,
                entry.TweakKey,
                GetName(entry.TweakKey),
                string.Join(Environment.NewLine, details),
                item.Status == TweakUndoStatus.Ready,
                item.CanRestoreOriginal);
        }

        private string GetName(string tweakKey) =>
            _toggles.TryGetValue(tweakKey, out ConfigurationItemViewModel? toggle) ? toggle.Name
            : _multiOptions.TryGetValue(tweakKey, out MultiOptionConfigurationItemViewModel? multiOption) ? multiOption.Name
            : tweakKey;

        private string DescribeAction(JournalEntry entry)
        {
            switch (entry.Direction)
            {
                case "Enable":
                    return Text("TweakHistory_TurnedOn");
                case "Disable":
                    return Text("TweakHistory_TurnedOff");
                case "Undo":
                    return Text("TweakHistory_Undo");
                case "RestoreOriginal":
                    return Text("TweakHistory_RestoredOriginal");
            }

            if (entry.Direction.StartsWith("Option", StringComparison.Ordinal)
                && int.TryParse(entry.Direction.AsSpan("Option".Length), out int index)
                && _multiOptions.TryGetValue(entry.TweakKey, out MultiOptionConfigurationItemViewModel? item)
                && index >= 0
                && index < item.Options.Count)
            {
                return Format("TweakHistory_ChangedTo", item.Options[index]);
            }

            return Text("TweakHistory_Changed");
        }

        private void ShowStatus(string message, InfoBarSeverity severity)
        {
            StatusMessage = message;
            StatusSeverity = severity;
            IsStatusOpen = true;
        }

        private static string Text(string key) => App.GetValueFromItemList(key);

        private static string Format(string key, string value) =>
            string.Format(CultureInfo.CurrentCulture, Text(key), value);

        private sealed record Item(JournalEntry Entry, TweakUndoStatus Status, bool CanRestoreOriginal);
    }

    public sealed record TweakHistoryRow(
        Guid EntryId,
        string TweakKey,
        string Title,
        string Details,
        bool CanUndo,
        bool CanRestoreOriginal);
}
