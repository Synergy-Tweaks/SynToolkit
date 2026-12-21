#nullable enable

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SynToolkit.Services;
using SynToolkit.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SynToolkit.Views
{
    internal sealed class BundledPowerPlanItem
    {
        // Cache theme brushes once to avoid repeated lookups that may fail during construction
        private static Brush? _accentBrush;
        private static Brush? _defaultBrush;

        private static Brush AccentBrush => _accentBrush ??= GetThemeBrush("AccentFillColorDefaultBrush");
        private static Brush DefaultBrush => _defaultBrush ??= GetThemeBrush("CardStrokeColorDefaultBrush");

        /// <summary>Gets the cached accent brush for external use (e.g., UpdateBuiltInPlanActiveBorder).</summary>
        internal static Brush GetAccentBrush() => AccentBrush;

        private static Brush GetThemeBrush(string resourceKey)
        {
            try
            {
                if (Application.Current?.Resources?.TryGetValue(resourceKey, out object? value) == true &&
                    value is Brush brush)
                {
                    return brush;
                }
            }
            catch (Exception exception)
            {
                App.logger.Debug(exception, "Unable to load theme brush {ResourceKey}.", resourceKey);
            }

            // Fallback to a default gray stroke if theme resource isn't available
            return new SolidColorBrush(Microsoft.UI.Colors.Gray);
        }

        public required BundledPowerPlan Plan { get; init; }
        public bool IsActive { get; init; }
        public bool IsApplying { get; init; }
        public bool IsApplyButtonEnabled { get; init; }

        public string DisplayName => Plan.DisplayName;
        public string Description => Plan.Description;

        public Brush BorderBrush => IsActive ? AccentBrush : DefaultBrush;

        public Thickness BorderThickness => IsActive ? new Thickness(2) : new Thickness(1);

        public string ApplyButtonLabel => IsApplying
            ? "Activating…"
            : "Activate";
    }

    public sealed partial class PowerPlansPage : Page
    {
        private readonly PowerPlanService _powerPlanService = new();
        private CancellationTokenSource _lifetimeCancellation = new();
        private PowerPlanSnapshot? _snapshot;
        private bool _isBusy = true;
        private bool _isPageLoaded;
        private bool _hasLoadedStatus;
        private int _lifetimeVersion;
        private IReadOnlyList<BundledPowerPlan> _allBundledPlans = Array.Empty<BundledPowerPlan>();
        private readonly Dictionary<string, Guid> _bundledPlanSchemeIds = new(StringComparer.OrdinalIgnoreCase);
        private string? _applyingBundledPlanFilePath;
        private bool _isBundledPlanOperationInProgress;

        public PowerPlansPage()
        {
            InitializeComponent();
            NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Disabled;
            LoadBundledPlans();
        }

        private void LoadBundledPlans()
        {
            _allBundledPlans = _powerPlanService.GetBundledPlans();
            ApplyBundledPlansFilter();
        }

        private void BundledPlansSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            {
                ApplyBundledPlansFilter();
            }
        }

        private void ApplyBundledPlansFilter()
        {
            string query = BundledPlansSearchBox?.Text?.Trim() ?? string.Empty;
            IReadOnlyList<BundledPowerPlan> matches = FilterBundledPlans(_allBundledPlans, query);

            BundledPlansListView.ItemsSource = matches
                .Select(CreateBundledPlanItem)
                .ToList();

            bool folderEmpty = _allBundledPlans.Count == 0;
            bool noMatches = !folderEmpty && matches.Count == 0;

            BundledPlansEmptyState.Visibility = folderEmpty ? Visibility.Visible : Visibility.Collapsed;
            BundledPlansNoMatchesState.Visibility = noMatches ? Visibility.Visible : Visibility.Collapsed;
            BundledPlansListView.Visibility = matches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private BundledPowerPlanItem CreateBundledPlanItem(BundledPowerPlan plan)
        {
            bool isActive = IsBundledPlanActive(plan);
            bool isApplying = string.Equals(
                _applyingBundledPlanFilePath,
                plan.FilePath,
                StringComparison.OrdinalIgnoreCase);
            bool canMutate = !_isBusy &&
                !_isBundledPlanOperationInProgress &&
                _snapshot is not null &&
                _powerPlanService.CanMutatePowerPlans;

            return new BundledPowerPlanItem
            {
                Plan = plan,
                IsActive = isActive,
                IsApplying = isApplying,
                IsApplyButtonEnabled = canMutate && !isActive && !isApplying
            };
        }

        private bool IsBundledPlanActive(BundledPowerPlan plan)
        {
            string? activePath = ResolveActiveBundledPlanFilePath();
            return activePath is not null &&
                string.Equals(activePath, plan.FilePath, StringComparison.OrdinalIgnoreCase);
        }

        private string? ResolveActiveBundledPlanFilePath()
        {
            if (_snapshot?.ActiveSchemeId is not Guid activeSchemeId)
            {
                return null;
            }

            List<string> mappedPaths = _bundledPlanSchemeIds
                .Where(pair => pair.Value == activeSchemeId)
                .Select(pair => pair.Key)
                .ToList();
            if (mappedPaths.Count == 1)
            {
                return mappedPaths[0];
            }

            string activeSchemeName = _snapshot.ActiveSchemeName;
            if (string.IsNullOrWhiteSpace(activeSchemeName))
            {
                return mappedPaths.Count > 0 ? mappedPaths[0] : null;
            }

            BundledPowerPlan? bestPlan = null;
            int bestScore = -1;
            foreach (BundledPowerPlan candidate in _allBundledPlans)
            {
                int score = GetBundledPlanMatchScore(candidate, activeSchemeName);
                if (score < 0)
                {
                    continue;
                }

                if (score > bestScore ||
                    (score == bestScore &&
                        bestPlan is not null &&
                        candidate.DisplayName.Length > bestPlan.DisplayName.Length))
                {
                    bestScore = score;
                    bestPlan = candidate;
                }
            }

            if (bestPlan is null)
            {
                return mappedPaths.Count > 0 ? mappedPaths[0] : null;
            }

            _bundledPlanSchemeIds[bestPlan.FilePath] = activeSchemeId;
            return bestPlan.FilePath;
        }

        internal static int GetBundledPlanMatchScore(BundledPowerPlan plan, string activeSchemeName)
        {
            if (string.IsNullOrWhiteSpace(activeSchemeName))
            {
                return -1;
            }

            if (string.Equals(plan.DisplayName, activeSchemeName, StringComparison.OrdinalIgnoreCase))
            {
                return 10_000 + plan.DisplayName.Length;
            }

            string fileStem = Path.GetFileNameWithoutExtension(plan.FileName);
            if (string.Equals(fileStem, activeSchemeName, StringComparison.OrdinalIgnoreCase))
            {
                return 9_000 + fileStem.Length;
            }

            int bestHintScore = -1;
            foreach (string hint in plan.ActiveSchemeNameHints)
            {
                if (string.IsNullOrWhiteSpace(hint))
                {
                    continue;
                }

                if (string.Equals(hint, activeSchemeName, StringComparison.OrdinalIgnoreCase))
                {
                    bestHintScore = Math.Max(bestHintScore, 8_000 + hint.Length);
                }
                else if (activeSchemeName.Contains(hint, StringComparison.OrdinalIgnoreCase))
                {
                    bestHintScore = Math.Max(bestHintScore, hint.Length);
                }
            }

            return bestHintScore;
        }

        private void ApplyActivePlanState(Guid schemeId, string schemeName)
        {
            ApplyActivePlanIdentity(schemeId, schemeName, CurrentPlanDescription.Text);
        }

        private void ApplyActivePlanIdentity(Guid schemeId, string schemeName, string schemeDescription)
        {
            _snapshot = _snapshot is not null
                ? _snapshot with
                {
                    ActiveSchemeId = schemeId,
                    ActiveSchemeName = schemeName
                }
                : new PowerPlanSnapshot(
                    schemeId,
                    schemeName,
                    false,
                    false,
                    false,
                    null,
                    null);

            CurrentPlanName.Text = schemeName;
            CurrentPlanId.Text = schemeId.ToString("D");
            bool hasDescription = !string.IsNullOrWhiteSpace(schemeDescription);
            string description = hasDescription ? schemeDescription.Trim() : string.Empty;
            CurrentPlanDescription.Text = description;
            CurrentPlanDescription.Visibility = hasDescription ? Visibility.Visible : Visibility.Collapsed;
            ToolTipService.SetToolTip(CurrentPlanName, schemeName);
            ToolTipService.SetToolTip(
                CurrentPlanDescription,
                hasDescription ? description : null);
            ApplyBundledPlansFilter();
        }

        internal static IReadOnlyList<BundledPowerPlan> FilterBundledPlans(
            IReadOnlyList<BundledPowerPlan> plans,
            string query)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return plans;
            }

            return plans
                .Where(plan =>
                    plan.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    plan.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        private void RefreshBundledPlansButton_Click(object sender, RoutedEventArgs e)
        {
            LoadBundledPlans();
        }

        private async void ExploreBuiltInButton_Click(object sender, RoutedEventArgs e) =>
            await ShowPowerPlanSettingsDialogAsync(initialBuiltIn: true);

        private async void ExploreBundledPlanButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: BundledPowerPlanItem item })
            {
                await ShowPowerPlanSettingsDialogAsync(initialFilePath: item.Plan.FilePath);
            }
        }

        private async void ComparePlansButton_Click(object sender, RoutedEventArgs e) =>
            await ShowPowerPlanSettingsDialogAsync(startComparing: true);

        private async void EditCurrentPlanButton_Click(object sender, RoutedEventArgs e)
        {
            if (_snapshot?.ActiveSchemeId is not Guid schemeId) return;
            await ShowPowerPlanEditorAsync(new InstalledPowerPlan(
                schemeId, _snapshot.ActiveSchemeName), autoSave: false);
        }

        private async void RenameCurrentPlanButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_isPageLoaded)
            {
                return;
            }

            if (!_powerPlanService.CanMutatePowerPlans)
            {
                ShowResult(
                    "Administrator access required",
                    "Restart SynToolkit as administrator to rename the active power plan.",
                    InfoBarSeverity.Warning);
                return;
            }

            try
            {
                CancellationToken token = _lifetimeCancellation.Token;
                (Guid schemeId, string currentName, string currentDescription) =
                    await _powerPlanService.GetActivePlanIdentityAsync(token);
                if (!_isPageLoaded)
                {
                    return;
                }

                TextBox nameBox = new()
                {
                    Header = "Plan name",
                    Text = currentName,
                    MaxLength = PowerPlanService.MaximumPlanNameLength,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                TextBox descriptionBox = new()
                {
                    Header = "Description",
                    Text = currentDescription,
                    MaxLength = PowerPlanService.MaximumPlanDescriptionLength,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    // Fixed height so long text scrolls inside the box instead of growing the dialog.
                    Height = 120,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                ScrollViewer.SetVerticalScrollBarVisibility(descriptionBox, ScrollBarVisibility.Auto);
                StackPanel fields = new() { Spacing = 14, Width = 360 };
                fields.Children.Add(nameBox);
                fields.Children.Add(descriptionBox);

                ContentDialog dialog = new()
                {
                    XamlRoot = XamlRoot,
                    Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                    Title = "Edit plan",
                    Content = fields,
                    PrimaryButtonText = "Save",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                    IsPrimaryButtonEnabled = false
                };

                void RefreshSaveEnabled(object? _, TextChangedEventArgs __)
                {
                    string trimmedName = nameBox.Text.Trim();
                    string trimmedDescription = descriptionBox.Text.Trim();
                    bool nameOk = trimmedName.Length > 0;
                    bool changed =
                        !string.Equals(trimmedName, currentName, StringComparison.Ordinal) ||
                        !string.Equals(trimmedDescription, currentDescription, StringComparison.Ordinal);
                    dialog.IsPrimaryButtonEnabled = nameOk && changed;
                }

                nameBox.TextChanged += RefreshSaveEnabled;
                descriptionBox.TextChanged += RefreshSaveEnabled;

                if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                {
                    return;
                }

                string newName = nameBox.Text;
                string newDescription = descriptionBox.Text;
                int lifetimeVersion = _lifetimeVersion;
                CancellationToken saveToken = _lifetimeCancellation.Token;
                SetBusy(true);
                try
                {
                    // GUID was captured when the dialog opened; rename that plan even if
                    // the active scheme changed while the dialog was open.
                    await _powerPlanService.RenameActivePlanAsync(
                        schemeId, newName, newDescription, saveToken);
                    if (!IsCurrentLifetime(lifetimeVersion, saveToken))
                    {
                        return;
                    }

                    if (!PowerPlanService.TryNormalizePlanIdentity(
                            newName, newDescription, out string savedName, out string savedDescription))
                    {
                        savedName = newName.Trim();
                        savedDescription = newDescription.Trim();
                    }

                    ApplyActivePlanIdentity(schemeId, savedName, savedDescription);
                    ShowResult(
                        "Plan updated",
                        $"Saved as “{savedName}”.",
                        InfoBarSeverity.Success);
                }
                finally
                {
                    if (IsCurrentLifetime(lifetimeVersion, saveToken))
                    {
                        SetBusy(false);
                    }
                }
            }
            catch (OperationCanceledException) { /* the page lifetime ended or a newer save replaced this one */ }
            catch (Exception exception)
            {
                App.logger.Error(exception, "Could not rename the active power plan.");
                if (_isPageLoaded)
                {
                    ShowResult("Could not rename plan", exception.Message, InfoBarSeverity.Error);
                }
            }
        }

        private async void CreatePlanButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                IReadOnlyList<InstalledPowerPlan> plans =
                    await _powerPlanService.GetInstalledPlansAsync(_lifetimeCancellation.Token);
                if (!_isPageLoaded) return;
                if (plans.Count == 0)
                {
                    ShowResult("No base plans", "Windows has no installed plan to copy.", InfoBarSeverity.Error);
                    return;
                }

                ComboBox basePicker = new()
                {
                    Header = "Copy from",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    DisplayMemberPath = nameof(InstalledPowerPlan.Name),
                    ItemsSource = plans
                };
                basePicker.SelectedItem = plans.FirstOrDefault(plan =>
                    plan.SchemeId == _snapshot?.ActiveSchemeId) ?? plans[0];
                TextBox nameBox = new()
                {
                    Header = "New plan name",
                    PlaceholderText = "My power plan",
                    MaxLength = 80
                };
                StackPanel fields = new() { Spacing = 14, MinWidth = 320 };
                fields.Children.Add(new TextBlock
                {
                    Text = "The base plan is copied. Your new plan becomes active, and edits save automatically.",
                    TextWrapping = TextWrapping.Wrap
                });
                fields.Children.Add(basePicker);
                fields.Children.Add(nameBox);
                ContentDialog dialog = new()
                {
                    XamlRoot = XamlRoot,
                    Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                    Title = "Create a power plan",
                    Content = fields,
                    PrimaryButtonText = "Create plan",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                    IsPrimaryButtonEnabled = false
                };
                nameBox.TextChanged += (_, _) =>
                    dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(nameBox.Text);
                if (await dialog.ShowAsync() != ContentDialogResult.Primary ||
                    basePicker.SelectedItem is not InstalledPowerPlan source) return;

                int lifetimeVersion = _lifetimeVersion;
                CancellationToken token = _lifetimeCancellation.Token;
                SetBusy(true);
                InstalledPowerPlan created;
                try
                {
                    created = await _powerPlanService.DuplicatePlanAsync(
                        source.SchemeId, nameBox.Text, activate: true, cancellationToken: token);
                    if (IsCurrentLifetime(lifetimeVersion, token))
                    {
                        await RefreshStatusAsync(token, lifetimeVersion, showErrors: false);
                    }
                }
                finally
                {
                    if (IsCurrentLifetime(lifetimeVersion, token)) SetBusy(false);
                }
                if (IsCurrentLifetime(lifetimeVersion, token))
                {
                    ShowResult("Plan created", $"{created.Name} is active. Changes in its editor save automatically.",
                        InfoBarSeverity.Success);
                    await ShowPowerPlanEditorAsync(created, autoSave: true);
                }
            }
            catch (OperationCanceledException) { /* the page lifetime ended before the editor opened */ }
            catch (Exception exception)
            {
                App.logger.Error(exception, "Could not create a power plan.");
                if (_isPageLoaded) ShowResult("Could not create plan", exception.Message, InfoBarSeverity.Error);
            }
        }

        private async Task ShowPowerPlanEditorAsync(InstalledPowerPlan plan, bool autoSave)
        {
            if (!_isPageLoaded) return;
            PowerPlanEditorDialog editor = new(_powerPlanService, plan, autoSave)
            {
                XamlRoot = XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style
            };
            try
            {
                await editor.ShowAsync();
                if (editor.PlanChanged && _isPageLoaded)
                {
                    int lifetimeVersion = _lifetimeVersion;
                    CancellationToken token = _lifetimeCancellation.Token;
                    await RefreshStatusAsync(token, lifetimeVersion, showErrors: true);
                }
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "Power-plan editor could not be opened.");
                if (_isPageLoaded) ShowResult("Editor unavailable", exception.Message, InfoBarSeverity.Error);
            }
        }

        private async Task ShowPowerPlanSettingsDialogAsync(
            string? initialFilePath = null,
            bool initialBuiltIn = false,
            bool startComparing = false)
        {
            if (!_isPageLoaded)
            {
                return;
            }

            PowerPlanSettingsDialog dialog = new(
                _allBundledPlans,
                _snapshot?.ActiveSchemeId,
                _snapshot?.ActiveSchemeName ?? string.Empty,
                initialFilePath,
                initialBuiltIn,
                startComparing)
            {
                XamlRoot = XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style
            };
            try
            {
                await dialog.ShowAsync();
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "Power settings viewer could not be opened.");
                if (_isPageLoaded)
                {
                    ShowResult("Viewer unavailable", exception.Message, InfoBarSeverity.Error);
                }
            }
        }

        private async void Page_Loaded(object sender, RoutedEventArgs e)
        {
            _isPageLoaded = true;
            ElevationInfoBar.IsOpen = !_powerPlanService.CanMutatePowerPlans;
            _lifetimeCancellation.Cancel();
            _lifetimeCancellation.Dispose();
            _lifetimeCancellation = new CancellationTokenSource();
            int lifetimeVersion = ++_lifetimeVersion;
            CancellationToken cancellationToken = _lifetimeCancellation.Token;

            if (_hasLoadedStatus)
            {
                SetBusy(false);
                return;
            }

            SetBusy(true);
            try
            {
                await RefreshStatusAsync(cancellationToken, lifetimeVersion, showErrors: true);
                if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    _hasLoadedStatus = true;
                }
            }
            finally
            {
                if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    SetBusy(false);
                }
            }
        }

        private void Page_Unloaded(object sender, RoutedEventArgs e)
        {
            _isPageLoaded = false;
            _lifetimeVersion++;
            _lifetimeCancellation.Cancel();
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            int lifetimeVersion = _lifetimeVersion;
            CancellationToken cancellationToken = _lifetimeCancellation.Token;
            SetBusy(true);
            try
            {
                await RefreshStatusAsync(cancellationToken, lifetimeVersion, showErrors: true);
            }
            finally
            {
                if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    SetBusy(false);
                }
            }
        }

        private async void ImportBuiltInButton_Click(object sender, RoutedEventArgs e) =>
            await RunOperationAsync(
                token => _powerPlanService.ImportBuiltInPlanAsync(token),
                "SynToolkit SOS Performance was imported and activated.");

        private async void ActivateBuiltInButton_Click(object sender, RoutedEventArgs e) =>
            await RunOperationAsync(
                token => _powerPlanService.ActivateSynToolkitPlanAsync(token),
                "SynToolkit SOS Performance is now active.");

        private async void RestorePreviousButton_Click(object sender, RoutedEventArgs e) =>
            await RunOperationAsync(
                token => _powerPlanService.RestorePreviousPlanAsync(token),
                "The previous power plan was restored.");

        private async void ActivateBalancedButton_Click(object sender, RoutedEventArgs e) =>
            await RunOperationAsync(
                token => _powerPlanService.ActivateBalancedPlanAsync(token),
                "Windows Balanced is now active.");

        private async void RemoveBuiltInButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy)
            {
                return;
            }

            ContentDialog confirmation = new()
            {
                XamlRoot = XamlRoot,
                Style = Microsoft.UI.Xaml.Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = "Remove SynToolkit SOS Performance?",
                Content = "If the plan is active, SynToolkit will restore your previous plan first. No other power plan will be removed.",
                PrimaryButtonText = "Remove",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };

            ContentDialogResult result;
            try
            {
                result = await confirmation.ShowAsync();
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "The remove-power-plan confirmation could not be displayed.");
                if (_isPageLoaded)
                {
                    ShowResult("Confirmation unavailable", exception.Message, InfoBarSeverity.Error);
                }
                return;
            }

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            if (!_isPageLoaded)
            {
                return;
            }

            await RunOperationAsync(
                token => _powerPlanService.RemoveSynToolkitPlanAsync(token),
                "The SynToolkit power plan was removed.");
        }

        private async void RestoreDefaultSchemesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy)
            {
                return;
            }

            ContentDialog confirmation = new()
            {
                XamlRoot = XamlRoot,
                Style = Microsoft.UI.Xaml.Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = "Restore default power plans?",
                Content = "This resets every Windows power plan to its default configuration, including SynToolkit's SOS Performance plan and any other custom plans you've created. This cannot be undone.",
                PrimaryButtonText = "Restore defaults",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };

            ContentDialogResult result;
            try
            {
                result = await confirmation.ShowAsync();
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "The restore-default-power-plans confirmation could not be displayed.");
                if (_isPageLoaded)
                {
                    ShowResult("Confirmation unavailable", exception.Message, InfoBarSeverity.Error);
                }
                return;
            }

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            if (!_isPageLoaded)
            {
                return;
            }

            await RunOperationAsync(
                token => _powerPlanService.RestoreDefaultSchemesAsync(token),
                "Windows power plans were restored to their defaults.");
        }

        private async void ImportCustomButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy)
            {
                return;
            }

            string? immutablePlanPath = null;
            int lifetimeVersion = _lifetimeVersion;
            CancellationToken cancellationToken = _lifetimeCancellation.Token;
            SetBusy(true);
            OperationInfoBar.IsOpen = false;
            try
            {
                string? selectedFilePath = ShowPowFilePicker();
                if (selectedFilePath is null)
                {
                    return;
                }

                immutablePlanPath = await SnapshotSelectedPlanAsync(selectedFilePath, cancellationToken);
                PowerPlanImportResult importResult = await _powerPlanService.ImportCustomPlanAsync(
                    immutablePlanPath,
                    cancellationToken);
                if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    ShowResult(
                        "Power plan imported",
                        $"{importResult.SchemeName} was imported and activated. ID: {importResult.SchemeId:D}",
                        InfoBarSeverity.Success);
                }
            }
            catch (OperationCanceledException)
            {
                // Navigating away cancels pre-import work. A started Windows
                // power-plan transaction still finishes or rolls back safely.
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "Custom .pow import failed.");
                if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    ShowResult("Power-plan import failed", exception.Message, InfoBarSeverity.Error);
                }
            }
            finally
            {
                if (immutablePlanPath is not null)
                {
                    TryDeleteTemporaryPlan(immutablePlanPath);
                }

                if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    await RefreshStatusAsync(cancellationToken, lifetimeVersion, showErrors: false);
                    if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                    {
                        SetBusy(false);
                    }
                }
            }
        }

        private async void ImportBundledPlanButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _isBundledPlanOperationInProgress)
            {
                return;
            }

            if (sender is not Button button || button.Tag is not BundledPowerPlanItem item)
            {
                return;
            }

            BundledPowerPlan plan = item.Plan;
            int lifetimeVersion = _lifetimeVersion;
            CancellationToken cancellationToken = _lifetimeCancellation.Token;
            _applyingBundledPlanFilePath = plan.FilePath;
            _isBundledPlanOperationInProgress = true;
            OperationInfoBar.IsOpen = false;
            ApplyBundledPlansFilter();
            UpdateButtonStates();
            try
            {
                PowerPlanImportResult importResult = await _powerPlanService.ImportCustomPlanAsync(
                    plan.FilePath,
                    cancellationToken);
                if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    _bundledPlanSchemeIds[plan.FilePath] = importResult.SchemeId;
                    ApplyActivePlanState(importResult.SchemeId, importResult.SchemeName);
                    ShowResult(
                        "Power plan imported",
                        $"{plan.DisplayName} imported and activated.",
                        InfoBarSeverity.Success);
                }
            }
            catch (OperationCanceledException)
            {
                // Navigating away cancels pre-import work.
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "Bundled .pow import failed for {PlanName}.", plan.DisplayName);
                if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    ShowResult("Power-plan import failed", exception.Message, InfoBarSeverity.Error);
                }
            }
            finally
            {
                _applyingBundledPlanFilePath = null;
                _isBundledPlanOperationInProgress = false;
                if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    await RefreshStatusAsync(cancellationToken, lifetimeVersion, showErrors: false);
                    if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                    {
                        ApplyBundledPlansFilter();
                        UpdateButtonStates();
                    }
                }
            }
        }

        private async void OpenPowerSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:powersleep"));
        }

        private async Task RunOperationAsync(
            Func<CancellationToken, Task> operation,
            string successMessage)
        {
            if (_isBusy)
            {
                return;
            }

            int lifetimeVersion = _lifetimeVersion;
            CancellationToken cancellationToken = _lifetimeCancellation.Token;
            SetBusy(true);
            OperationInfoBar.IsOpen = false;
            try
            {
                await operation(cancellationToken);
                if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    ShowResult("Power plan updated", successMessage, InfoBarSeverity.Success);
                }
            }
            catch (OperationCanceledException)
            {
                // Navigating away cancels the operation without showing an error.
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "A power-plan operation failed.");
                if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    ShowResult("Power-plan operation failed", exception.Message, InfoBarSeverity.Error);
                }
            }
            finally
            {
                if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    await RefreshStatusAsync(cancellationToken, lifetimeVersion, showErrors: false);
                    if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                    {
                        SetBusy(false);
                    }
                }
            }
        }

        private async Task RefreshStatusAsync(
            CancellationToken cancellationToken,
            int lifetimeVersion,
            bool showErrors)
        {
            if (!IsCurrentLifetime(lifetimeVersion, cancellationToken))
            {
                return;
            }

            StatusProgressRing.IsActive = true;
            StatusProgressRing.Visibility = Visibility.Visible;
            try
            {
                PowerPlanSnapshot snapshot = await _powerPlanService.GetStateAsync(cancellationToken);
                if (!IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    return;
                }

                _snapshot = snapshot;
                string activeDescription = string.Empty;
                if (snapshot.ActiveSchemeId is Guid activeSchemeId)
                {
                    try
                    {
                        (_, activeDescription) = await Task.Run(
                            () => PowerSettingsHelper.ReadPlanIdentity(activeSchemeId),
                            cancellationToken);
                    }
                    catch (Exception descriptionException)
                    {
                        App.logger.Debug(
                            descriptionException,
                            "Unable to read the active power-plan description.");
                    }
                }
                if (!IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    return;
                }
                ApplyActivePlanDisplayFromSnapshot(activeDescription);

                BuiltInPlanState.Text = _snapshot.HasSynToolkitSchemeConflict
                    ? "Reserved ID conflict — not managed"
                    : _snapshot.IsSynToolkitPlanActive
                        ? "Active"
                        : _snapshot.IsSynToolkitPlanInstalled
                            ? "Installed"
                            : "Not imported";
                UpdateBuiltInPlanActiveBorder();

                PreviousPlanState.Text = _snapshot.PreviousSchemeId is Guid previousSchemeId
                    ? $"Previous plan: {_snapshot.PreviousSchemeName ?? previousSchemeId.ToString("D")}" 
                    : "No previous plan has been recorded.";
            }
            catch (OperationCanceledException)
            {
                // The page is no longer current.
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "Unable to read the current power-plan state.");
                if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    _snapshot = null;
                    CurrentPlanName.Text = "Power-plan status unavailable";
                    CurrentPlanDescription.Text = string.Empty;
                    CurrentPlanDescription.Visibility = Visibility.Collapsed;
                    CurrentPlanId.Text = string.Empty;
                    UpdateBuiltInPlanActiveBorder();
                    if (showErrors)
                    {
                        ShowResult("Status unavailable", exception.Message, InfoBarSeverity.Error);
                    }
                }
            }
            finally
            {
                if (IsCurrentLifetime(lifetimeVersion, cancellationToken))
                {
                    StatusProgressRing.IsActive = _isBusy;
                    StatusProgressRing.Visibility = _isBusy ? Visibility.Visible : Visibility.Collapsed;
                    ApplyBundledPlansFilter();
                    UpdateButtonStates();
                }
            }
        }

        private bool IsCurrentLifetime(int lifetimeVersion, CancellationToken cancellationToken) =>
            _isPageLoaded &&
            lifetimeVersion == _lifetimeVersion &&
            !cancellationToken.IsCancellationRequested;

        private void SetBusy(bool isBusy)
        {
            _isBusy = isBusy;
            StatusProgressRing.IsActive = isBusy;
            StatusProgressRing.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
            UpdateButtonStates();
        }

        private void ApplyActivePlanDisplayFromSnapshot(string? schemeDescription = null)
        {
            if (_snapshot is null)
            {
                return;
            }

            CurrentPlanName.Text = _snapshot.ActiveSchemeName;
            CurrentPlanId.Text = _snapshot.ActiveSchemeId?.ToString("D") ?? "Active plan ID unavailable";
            ToolTipService.SetToolTip(CurrentPlanName, _snapshot.ActiveSchemeName);
            if (schemeDescription is not null)
            {
                bool hasDescription = !string.IsNullOrWhiteSpace(schemeDescription);
                string description = hasDescription ? schemeDescription.Trim() : string.Empty;
                CurrentPlanDescription.Text = description;
                CurrentPlanDescription.Visibility = hasDescription ? Visibility.Visible : Visibility.Collapsed;
                ToolTipService.SetToolTip(
                    CurrentPlanDescription,
                    hasDescription ? description : null);
            }
        }

        private void UpdateBuiltInPlanActiveBorder()
        {
            if (_snapshot?.IsSynToolkitPlanActive == true)
            {
                BuiltInPlanActiveBorder.BorderBrush = BundledPowerPlanItem.GetAccentBrush();
                BuiltInPlanActiveBorder.BorderThickness = new Thickness(2);
                return;
            }

            BuiltInPlanActiveBorder.BorderThickness = new Thickness(0);
        }

        private void UpdateButtonStates()
        {
            bool stateReady = _snapshot is not null;
            bool hasConflict = _snapshot?.HasSynToolkitSchemeConflict == true;
            bool canMutate = !_isBusy &&
                !_isBundledPlanOperationInProgress &&
                stateReady &&
                _powerPlanService.CanMutatePowerPlans;
            RefreshButton.IsEnabled = !_isBusy && !_isBundledPlanOperationInProgress;
            RefreshBundledPlansButton.IsEnabled = !_isBusy && !_isBundledPlanOperationInProgress;
            ComparePlansButton.IsEnabled = !_isBusy &&
                !_isBundledPlanOperationInProgress &&
                _snapshot?.ActiveSchemeId is not null;
            EditCurrentPlanButton.IsEnabled = canMutate && _snapshot?.ActiveSchemeId is not null;
            RenameCurrentPlanButton.IsEnabled = canMutate && _snapshot?.ActiveSchemeId is not null;
            CreatePlanButton.IsEnabled = canMutate;
            ImportBuiltInButton.IsEnabled = canMutate && !hasConflict;
            ImportCustomButton.IsEnabled = canMutate;
            ActivateBuiltInButton.IsEnabled = canMutate && !hasConflict && _snapshot?.IsSynToolkitPlanInstalled == true && _snapshot.IsSynToolkitPlanActive == false;
            RemoveBuiltInButton.IsEnabled = canMutate && !hasConflict && _snapshot?.IsSynToolkitPlanInstalled == true;
            RestorePreviousButton.IsEnabled = canMutate && _snapshot?.PreviousSchemeId is not null;
            ActivateBalancedButton.IsEnabled = canMutate && _snapshot?.ActiveSchemeId is Guid activeSchemeId && activeSchemeId != PowerPlanService.BalancedSchemeId;
            RestoreDefaultSchemesButton.IsEnabled = canMutate;
            ApplyBundledPlansFilter();
        }

        /// <summary>
        private static string? ShowPowFilePicker()
        {
            IntPtr windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(App.m_window);
            return NativeFileDialogHelper.ShowOpenFileDialog(windowHandle, "Windows power plan (*.pow)|*.pow");
        }

        private static async Task<string> SnapshotSelectedPlanAsync(
            string sourceFilePath,
            CancellationToken cancellationToken)
        {
            if (!string.Equals(Path.GetExtension(sourceFilePath), ".pow", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Only Windows .pow power-plan files can be imported.");
            }

            FileInfo sourceInfo = new(sourceFilePath);
            long maximumBytes = PowerPlanService.MaximumPlanFileBytes;
            if (!sourceInfo.Exists || sourceInfo.Length == 0 || sourceInfo.Length > maximumBytes)
            {
                throw new InvalidDataException("The selected .pow file is empty or larger than 64 MB.");
            }

            string destinationPath = Path.Combine(
                Path.GetTempPath(),
                $"SynToolkit-Picker-{Guid.NewGuid():N}.pow");

            try
            {
                await using FileStream source = new(
                    sourceFilePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using FileStream destination = new(
                    destinationPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                await PowerPlanService.CopyBoundedAsync(source, destination, cancellationToken);
                await destination.FlushAsync(cancellationToken);
                return destinationPath;
            }
            catch
            {
                TryDeleteTemporaryPlan(destinationPath);
                throw;
            }
        }

        private static void TryDeleteTemporaryPlan(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception exception)
            {
                App.logger.Debug(exception, "Unable to remove temporary selected power-plan file {Path}.", path);
            }
        }

        private void ShowResult(string title, string message, InfoBarSeverity severity)
        {
            OperationInfoBar.Title = title;
            OperationInfoBar.Message = string.IsNullOrWhiteSpace(message)
                ? "Windows did not return any additional details. Check the SynToolkit log, then try again as administrator."
                : message.Trim();
            OperationInfoBar.Severity = severity;
            OperationInfoBar.IsOpen = true;
        }
    }
}
