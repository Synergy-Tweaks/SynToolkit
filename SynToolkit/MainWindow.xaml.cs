using SynToolkit.Enums;
using SynToolkit.Services;
using SynToolkit.Services.SynergyOsUpdate;
using SynToolkit.Services.SynToolkitUpdate;
using SynToolkit.Utils;
using SynToolkit.ViewModels;
using SynToolkit.Views;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.WinUI;
using CommunityToolkit.WinUI.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using WinUIEx;

namespace SynToolkit
{
    public sealed partial class MainWindow : Window
    {
        public List<IConfigurationItem> RootList { get; set; }
        private bool _isSynchronizingNavigationSelection;
        private bool _isNavigating;
        private const int MaximumMainFrameHistoryEntries = 16;

        private const int DefaultWindowWidth = 1250;
        private const int DefaultWindowHeight = 850;
        private const int MinimumWindowWidth = 516;
        private const int MinimumWindowHeight = 491;
        private const int PersistableMinimumWidth = 800;
        private const int PersistableMinimumHeight = 600;

        private SynergyOsCachedRelease _pendingSynergyOsRelease;
        private int _synergyOsUpdateCheckRunning;
        private SynToolkitCachedRelease _pendingSynToolkitRelease;
        private int _synToolkitUpdateCheckRunning;
        private int _badgeUpdatePending;

        public MainWindow()
        {
            this.InitializeComponent();
            App.LogStartupMark("MainWindow InitializeComponent");
            BackdropHelper.ApplySafeMicaFallback(this, RootGrid);

            // Configure the existing presenter. Replacing it with OverlappedPresenter.Create()
            // resets the window to a compact default and is a common WinUI 3 size-loss bug,
            // especially when a smaller splash window is already visible.
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.PreferredMinimumWidth = MinimumWindowWidth;
                presenter.PreferredMinimumHeight = MinimumWindowHeight;
                presenter.IsMaximizable = true;
            }

            AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;
            ExtendsContentIntoTitleBar = true;
            ApplyWindowIcon();
            ApplyWinterTheme(WinterThemeHelper.IsEnabled);

            LoadText();
            LoadExperiments();
            RegisterSearchShortcut();
            App.LogStartupMark("MainWindow text/experiments");

            // Setup root list
            RootList = new List<IConfigurationItem>();
            foreach (IConfigurationItem item in App._host.Services.GetServices<LinksViewModel>())
            {
                /*if (!item.Type.ToString().Contains("SubMenu"))*/
                RootList.Add(item);
            }
            foreach (IConfigurationItem item in App._host.Services.GetServices<ConfigurationItemViewModel>())
            {
                /*if (!item.Type.ToString().Contains("SubMenu"))*/
                RootList.Add(item);
            }
            foreach (IConfigurationItem item in App._host.Services.GetServices<MultiOptionConfigurationItemViewModel>())
            {
                /*if (!item.Type.ToString().Contains("SubMenu"))*/
                RootList.Add(item);
            }
            foreach (IConfigurationItem item in App._host.Services.GetServices<ConfigurationSubMenuViewModel>())
            {
                /*if (!item.Type.ToString().Contains("SubMenu"))*/
                RootList.Add(item);
            }
            foreach (IConfigurationItem item in App._host.Services.GetServices<ConfigurationButtonViewModel>())
            {
                /*if (!item.Type.ToString().Contains("SubMenu"))*/
                RootList.Add(item);
            }
            App.RootList = this.RootList;
            App.LogStartupMark("MainWindow RootList");
            App.CurrentCategory = "SynToolkit.Views.HomePage";
            SynchronizeNavigationSelection(Home);
            Navigate(
                typeof(Views.HomePage),
                new Microsoft.UI.Xaml.Media.Animation.EntranceNavigationTransitionInfo());
            App.LogStartupMark("MainWindow HomePage navigate");
            SetTitleBar(AppTitleBar);
            SetWindowPosSize();
            InitializeAccountHeader();
            InitializeGpuTabIcon();
            _ = RefreshNeedsAttentionBadgeAsync();
            Activated += OnMainWindowActivated;
            Activated += OnMainWindowActivatedForSynergyOsUpdate;
            Activated += OnMainWindowActivatedForSynToolkitUpdate;
            this.Closed += AppBehaviorHelper.HandleMainWindowClosed;

            SubscribeToConfigurationChanges();

            // Probe configuration states only after the window exists. The probes
            // spawn processes and can take seconds; doing them here keeps startup fast.
            RefreshConfigurationStatesInBackground();
        }

        private void OnMainWindowActivated(object sender, WindowActivatedEventArgs e)
        {
            App.LogStartupMark("MainWindow Activated event");
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                return;
            }

            Activated -= OnMainWindowActivated;
            ApplyWindowPlacement();
        }

        private void OnMainWindowActivatedForSynergyOsUpdate(object sender, WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                return;
            }

            _ = RunSynergyOsUpdateCheckAsync(forceRefresh: false, ignoreSessionGate: false);
        }

        private void OnMainWindowActivatedForSynToolkitUpdate(object sender, WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                return;
            }

            _ = RunSynToolkitUpdateCheckAsync(forceRefresh: false, ignoreSessionGate: false);
        }

        internal void ApplyWindowPlacement()
        {
            SetWindowPosSize();
        }

        internal void StartSynergyOsUpdateChecks()
        {
            _ = RunSynergyOsUpdateCheckAsync(forceRefresh: false, ignoreSessionGate: false);
        }

        internal void StartSynToolkitUpdateChecks()
        {
            _ = RunSynToolkitUpdateCheckAsync(forceRefresh: false, ignoreSessionGate: false);
        }

        /// <summary>
        /// Manual Settings check: always refreshes availability status and never re-opens the notice.
        /// </summary>
        internal Task<SynergyOsUpdateCheckResult> CheckSynergyOsUpdatesFromSettingsAsync(
            CancellationToken cancellationToken = default) =>
            SynergyOsUpdateChecker.Default.CheckAsync(
                forceRefresh: true,
                ignoreSessionGate: true,
                cancellationToken);

        /// <summary>
        /// Manual Settings check for SynToolkit: refreshes status without re-opening the notice.
        /// </summary>
        internal Task<SynToolkitUpdateCheckResult> CheckSynToolkitUpdatesFromSettingsAsync(
            CancellationToken cancellationToken = default) =>
            SynToolkitUpdateChecker.Default.CheckAsync(
                forceRefresh: true,
                ignoreSessionGate: true,
                cancellationToken);

        private async Task<SynergyOsUpdateCheckResult> RunSynergyOsUpdateCheckAsync(
            bool forceRefresh,
            bool ignoreSessionGate,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.CompareExchange(ref _synergyOsUpdateCheckRunning, 1, 0) != 0)
            {
                return new SynergyOsUpdateCheckResult(
                    SynergyOsUpdateCheckOutcome.SkippedThrottled,
                    null,
                    null,
                    SynergyOsUpdateNotifyReason.NotNewer,
                    ShouldNotify: false,
                    null);
            }

            try
            {
                SynergyOsUpdateCheckResult result = await SynergyOsUpdateChecker.Default
                    .CheckAsync(forceRefresh, ignoreSessionGate, cancellationToken)
                    .ConfigureAwait(false);

                bool showBanner = result.Latest is not null &&
                    (result.ShouldNotify ||
                     (ignoreSessionGate && result.Outcome == SynergyOsUpdateCheckOutcome.UpdateAvailable));

                if (showBanner)
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        ShowSynergyOsUpdateInfoBar(result);
                        SynergyOsUpdateChecker.Default.MarkNotifiedThisSession();
                    });
                }

                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                App.logger.Debug(exception, "SynergyOS update UI check failed.");
                return new SynergyOsUpdateCheckResult(
                    SynergyOsUpdateCheckOutcome.Failed,
                    null,
                    null,
                    SynergyOsUpdateNotifyReason.LatestUnknown,
                    ShouldNotify: false,
                    "SynergyOsUpdate_CouldNotCheck");
            }
            finally
            {
                Interlocked.Exchange(ref _synergyOsUpdateCheckRunning, 0);
            }
        }

        private void ShowSynergyOsUpdateInfoBar(SynergyOsUpdateCheckResult result)
        {
            if (result.Latest is null || result.InstalledVersion is null)
            {
                return;
            }

            _pendingSynergyOsRelease = result.Latest;

            SynergyOsUpdateNoticeModel notice = SynergyOsUpdateNotice.Create(
                result.Latest.Version,
                result.InstalledVersion,
                result.Latest.PublishedAtUtc,
                key => App.GetValueFromItemList(key),
                CultureInfo.CurrentCulture);

            SynergyOsUpdateInfoBar.Title = notice.Title;
            SynergyOsUpdateInfoBar.Message = notice.BodyLine;
            if (notice.HasPublishedLine)
            {
                SynergyOsUpdatePublished.Text = notice.PublishedLine;
                SynergyOsUpdatePublished.Visibility = Visibility.Visible;
            }
            else
            {
                SynergyOsUpdatePublished.Text = string.Empty;
                SynergyOsUpdatePublished.Visibility = Visibility.Collapsed;
            }

            SynergyOsViewReleaseButton.Content = notice.ViewReleaseLabel;
            SynergyOsRemindLaterButton.Content = notice.RemindLaterLabel;
            SynergyOsSkipVersionButton.Content = notice.SkipVersionLabel;
            SynergyOsUpdateInfoBar.IsOpen = true;
        }

        private async void SynergyOsViewReleaseButton_Click(object sender, RoutedEventArgs e)
        {
            await CommunityLinks.LaunchUriAsync(SynergyOsReleaseUrl.ResolveSafeOpenUrl());
        }

        private void SynergyOsRemindLaterButton_Click(object sender, RoutedEventArgs e)
        {
            if (_pendingSynergyOsRelease is not null)
            {
                SynergyOsUpdateChecker.Default.RemindLater(_pendingSynergyOsRelease);
            }

            SynergyOsUpdateInfoBar.IsOpen = false;
            _pendingSynergyOsRelease = null;
        }

        private void SynergyOsSkipVersionButton_Click(object sender, RoutedEventArgs e)
        {
            if (_pendingSynergyOsRelease is not null)
            {
                SynergyOsUpdateChecker.Default.SkipVersion(_pendingSynergyOsRelease);
            }

            SynergyOsUpdateInfoBar.IsOpen = false;
            _pendingSynergyOsRelease = null;
        }

        private async Task<SynToolkitUpdateCheckResult> RunSynToolkitUpdateCheckAsync(
            bool forceRefresh,
            bool ignoreSessionGate,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.CompareExchange(ref _synToolkitUpdateCheckRunning, 1, 0) != 0)
            {
                return new SynToolkitUpdateCheckResult(
                    SynToolkitUpdateCheckOutcome.SkippedThrottled,
                    null,
                    null,
                    SynToolkitUpdateNotifyReason.NotNewer,
                    ShouldNotify: false,
                    null);
            }

            try
            {
                SynToolkitUpdateCheckResult result = await SynToolkitUpdateChecker.Default
                    .CheckAsync(forceRefresh, ignoreSessionGate, cancellationToken)
                    .ConfigureAwait(false);

                bool showBanner = result.Latest is not null &&
                    (result.ShouldNotify ||
                     (ignoreSessionGate && result.Outcome == SynToolkitUpdateCheckOutcome.UpdateAvailable));

                if (showBanner)
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        ShowSynToolkitUpdateInfoBar(result);
                        SynToolkitUpdateChecker.Default.MarkNotifiedThisSession();
                    });
                }

                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                App.logger.Debug(exception, "SynToolkit update UI check failed.");
                return new SynToolkitUpdateCheckResult(
                    SynToolkitUpdateCheckOutcome.Failed,
                    null,
                    null,
                    SynToolkitUpdateNotifyReason.LatestUnknown,
                    ShouldNotify: false,
                    "SynToolkitUpdate_CouldNotCheck");
            }
            finally
            {
                Interlocked.Exchange(ref _synToolkitUpdateCheckRunning, 0);
            }
        }

        private void ShowSynToolkitUpdateInfoBar(SynToolkitUpdateCheckResult result)
        {
            if (result.Latest is null || result.InstalledVersion is null)
            {
                return;
            }

            _pendingSynToolkitRelease = result.Latest;

            SynToolkitUpdateNoticeModel notice = SynToolkitUpdateNotice.Create(
                result.Latest.Version,
                result.InstalledVersion,
                result.Latest.PublishedAtUtc,
                key => App.GetValueFromItemList(key),
                CultureInfo.CurrentCulture);

            SynToolkitUpdateInfoBar.Title = notice.Title;
            SynToolkitUpdateInfoBar.Message = notice.BodyLine;
            if (notice.HasPublishedLine)
            {
                SynToolkitUpdatePublished.Text = notice.PublishedLine;
                SynToolkitUpdatePublished.Visibility = Visibility.Visible;
            }
            else
            {
                SynToolkitUpdatePublished.Text = string.Empty;
                SynToolkitUpdatePublished.Visibility = Visibility.Collapsed;
            }

            SynToolkitViewReleaseButton.Content = notice.ViewReleaseLabel;
            SynToolkitRemindLaterButton.Content = notice.RemindLaterLabel;
            SynToolkitSkipVersionButton.Content = notice.SkipVersionLabel;
            SynToolkitUpdateInfoBar.IsOpen = true;
        }

        private async void SynToolkitViewReleaseButton_Click(object sender, RoutedEventArgs e)
        {
            await CommunityLinks.LaunchUriAsync(SynToolkitReleaseUrl.ResolveSafeOpenUrl());
        }

        private void SynToolkitRemindLaterButton_Click(object sender, RoutedEventArgs e)
        {
            if (_pendingSynToolkitRelease is not null)
            {
                SynToolkitUpdateChecker.Default.RemindLater(_pendingSynToolkitRelease);
            }

            SynToolkitUpdateInfoBar.IsOpen = false;
            _pendingSynToolkitRelease = null;
        }

        private void SynToolkitSkipVersionButton_Click(object sender, RoutedEventArgs e)
        {
            if (_pendingSynToolkitRelease is not null)
            {
                SynToolkitUpdateChecker.Default.SkipVersion(_pendingSynToolkitRelease);
            }

            SynToolkitUpdateInfoBar.IsOpen = false;
            _pendingSynToolkitRelease = null;
        }

        private void InitializeAccountHeader()
        {
            try
            {
                IUserAccountInfoService accountInfoService =
                    App._host.Services.GetRequiredService<IUserAccountInfoService>();
                AccountHeader.SetAccountInfo(accountInfoService.GetPlaceholder());
                _ = LoadAccountHeaderAsync(accountInfoService);
            }
            catch (Exception exception)
            {
                App.logger.Warn(exception, "Unable to initialize the navigation account header.");
            }
        }

        private async Task LoadAccountHeaderAsync(IUserAccountInfoService accountInfoService)
        {
            try
            {
                Models.UserAccountInfo accountInfo = await accountInfoService.GetCurrentUserAsync();
                AccountHeader.SetAccountInfo(accountInfo);
                App.UpdateDisplayUserName(accountInfo.DisplayName);
            }
            catch (Exception exception)
            {
                App.logger.Warn(exception, "Unable to load the navigation account header.");
            }
        }

        /// <summary>
        /// GPU sidebar icon resolved from <see cref="GpuDetectionService"/>. Starts as the
        /// generic GPU glyph and swaps to AMD/NVIDIA once the cached vendor result is ready.
        /// Intel and unknown/failed detection keep the default icon.
        /// </summary>
        public string GpuTabIconSource { get; private set; } = GpuDetectionService.DefaultGpuIconPath;

        private void InitializeGpuTabIcon()
        {
            try
            {
                ApplyGpuTabIcon(GpuDetectionService.DefaultGpuIconPath);
                _ = LoadGpuTabIconAsync();
            }
            catch (Exception exception)
            {
                App.logger.Warn(exception, "Unable to initialize the GPU navigation icon.");
            }
        }

        private async Task LoadGpuTabIconAsync()
        {
            try
            {
                string iconPath = await Task.Run(() => GpuDetectionService.GetGpuTabIconPath());
                DispatcherQueue.TryEnqueue(() => ApplyGpuTabIcon(iconPath));
            }
            catch (Exception exception)
            {
                App.logger.Warn(exception, "Unable to resolve the GPU navigation icon.");
                DispatcherQueue.TryEnqueue(() => ApplyGpuTabIcon(GpuDetectionService.DefaultGpuIconPath));
            }
        }

        private void ApplyGpuTabIcon(string iconPath)
        {
            string resolvedPath = Uri.TryCreate(iconPath, UriKind.Absolute, out _)
                ? iconPath
                : GpuDetectionService.DefaultGpuIconPath;

            GpuTabIconSource = resolvedPath;
            if (GpuTabIcon is null)
            {
                return;
            }

            GpuTabIcon.Source = new BitmapImage(new Uri(resolvedPath));
        }

        private void SubscribeToConfigurationChanges()
        {
            try
            {
                // Stores are registered as keyed singletons, so GetServices<ConfigurationStore>()
                // returns nothing. Subscribe through the view models that own each store.
                IEnumerable<ConfigurationItemViewModel> items =
                    App._host?.Services?.GetServices<ConfigurationItemViewModel>();
                if (items == null) return;

                foreach (ConfigurationItemViewModel item in items)
                {
                    item.Store.CurrentSettingChanged += OnConfigurationChanged;
                }
            }
            catch (Exception ex)
            {
                App.logger?.Warn(ex, "Failed to subscribe to configuration changes.");
            }
        }

        private void OnConfigurationChanged()
        {
            // Probes can raise this many times in a row (startup refresh, profile apply).
            // Coalesce them into one badge update instead of one per item.
            if (Interlocked.CompareExchange(ref _badgeUpdatePending, 1, 0) != 0)
            {
                return;
            }

            if (DispatcherQueue?.TryEnqueue(() =>
                {
                    Volatile.Write(ref _badgeUpdatePending, 0);
                    UpdateNavigationBadges();
                }) != true)
            {
                Volatile.Write(ref _badgeUpdatePending, 0);
            }
        }

        public void LoadExperiments()
        {
            
        }

        public bool IsFullscreen()
        {
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hWnd);
            AppWindow appWindow = AppWindow.GetFromWindowId(windowId);

            if (appWindow.Presenter is OverlappedPresenter presenter)
            {
                if (presenter.State == OverlappedPresenterState.Maximized)
                {
                    return true;
                }
            }
            return false;
        }

        public void LoadText()
        {
            // Updates
            UpdateTitleBar.Title = App.GetValueFromItemList("NewUpdateDesc");
            LearnMoreBtn.Content = App.GetValueFromItemList("LearnMore");

            // Navigation Items
            Home.Content = App.GetValueFromItemList("Home");
            GeneralGroupHeader.Content = App.GetValueFromItemList("Nav_GroupGeneral");
            DevicesGroupHeader.Content = App.GetValueFromItemList("Nav_GroupDevices");
            AppsGroupHeader.Content = App.GetValueFromItemList("Nav_GroupApps");
            WindowsGroupHeader.Content = App.GetValueFromItemList("Nav_GroupWindows");
            NeedsAttentionText.Text = App.GetValueFromItemList("NeedsAttention");
            AudioMixer.Content = App.GetValueFromItemList("AudioMixer");
            InstallerText.Text = App.GetValueFromItemList("Installer");
            Uninstaller.Content = App.GetValueFromItemList("Uninstaller");
            PowerPlansText.Text = App.GetValueFromItemList("PowerPlans");
            GamesText.Text = App.GetValueFromItemList("Games");
            AdjustmentsText.Text = App.GetValueFromItemList("Adjustments");
            Gpu.Content = App.GetValueFromItemList("Gpu");
            Display.Content = App.GetValueFromItemList("Display");
            Specs.Content = App.GetValueFromItemList("Specs");
            DrivesCleaner.Content = App.GetValueFromItemList("DrivesCleaner");
            TweaksText.Text = App.GetValueFromItemList("Tweaks");
            GeneralConfigText.Text = App.GetValueFromItemList("GeneralConfig");
            InterfaceText.Text = App.GetValueFromItemList("Interface");
            WindowsText.Text = App.GetValueFromItemList("Windows");
            AdvancedText.Text = App.GetValueFromItemList("Advanced");
            SecurityText.Text = App.GetValueFromItemList("Security");
            TroubleshootingText.Text = App.GetValueFromItemList("Troubleshooting");
            Setting.Content = App.GetValueFromItemList("Settings");

            // Search Box
            SearchBox.PlaceholderText = App.GetValueFromItemList("SearchPlaceholder");

            // Initialize navigation badges
            UpdateNavigationBadges();
            UpdateNewBadges();
        }

        /// <summary>
        /// Shows or hides persisted NEW badges for flagged navigation tabs.
        /// </summary>
        public void UpdateNewBadges()
        {
            SetNewBadgeVisibility(InstallerNewBadgeBorder, "Installer");
            SetNewBadgeVisibility(PowerPlansNewBadgeBorder, "PowerPlans");
            SetNewBadgeVisibility(GamesNewBadgeBorder, "Games");
            SetNewBadgeVisibility(AdjustmentsNewBadgeBorder, "Customizations");
            SetNewBadgeVisibility(AdvancedNewBadgeBorder, "AdvancedConfigurations");
            SetNewBadgeVisibility(TweaksNewBadgeBorder, "Tweaks");
        }

        private static void SetNewBadgeVisibility(Border border, string tabId)
        {
            border.Visibility = NavigationNewBadgeService.ShouldShowNewBadge(tabId)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void MarkCurrentTabNewBadgeSeenIfNeeded()
        {
            if (NavigationNewBadgeService.MarkTabSeenForNavigationTag(App.CurrentCategory))
            {
                UpdateNewBadges();
            }
        }

        public void UpdateNeedsAttentionBadge(int count)
        {
            int boundedCount = Math.Max(0, count);
            NeedsAttentionBadge.Text = boundedCount > 99 ? "99+" : boundedCount.ToString();
            NeedsAttentionBadgeBorder.Visibility = boundedCount > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
            UpdateNeedsAttentionIcon(boundedCount > 0);
        }

        /// <summary>
        /// The tab doubles as a status light: a yellow warning triangle while anything needs
        /// reviewing, and a green checkmark once the list is clear.
        /// </summary>
        private void UpdateNeedsAttentionIcon(bool hasWarnings)
        {
            if (hasWarnings)
            {
                NeedsAttention.Icon = new FontIcon
                {
                    Glyph = "\uE7BA",
                    Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0xF4, 0xB4, 0x00))
                };
            }
            else
            {
                NeedsAttention.Icon = new ImageIcon
                {
                    Source = ImageSourceCache.Get("ms-appx:///assets/Icons/AttentionCheckmark.png")
                };
            }
        }

        public void UpdateInstallerUpdateBadge(int count)
        {
            int boundedCount = Math.Max(0, count);
            InstallerUpdateBadge.Text = boundedCount > 99 ? "99+" : boundedCount.ToString();
            InstallerUpdateBadgeBorder.Visibility = boundedCount > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        /// <summary>
        /// Probes configuration states in the background and applies them on the UI
        /// thread. Called once after startup; pages refresh their own items when loaded.
        /// </summary>
        private void RefreshConfigurationStatesInBackground()
        {
            DispatcherQueue dispatcher = DispatcherQueue;
            List<ConfigurationItemViewModel> configItems =
                App._host.Services.GetServices<ConfigurationItemViewModel>().ToList();
            List<MultiOptionConfigurationItemViewModel> multiItems =
                App._host.Services.GetServices<MultiOptionConfigurationItemViewModel>().ToList();

            _ = Task.Run(() =>
            {
                Parallel.ForEach(configItems, item =>
                {
                    int version = item.StateVersion;
                    try
                    {
                        bool detected = item.ProbeCurrentSetting();
                        dispatcher.TryEnqueue(() => item.TryApplyProbedSetting(detected, version));
                    }
                    catch (Exception exception)
                    {
                        dispatcher.TryEnqueue(() => item.TryApplyProbeFailure(exception, version));
                    }
                });

                Parallel.ForEach(multiItems, item =>
                {
                    int version = item.StateVersion;
                    try
                    {
                        string detected = item.ProbeCurrentSetting();
                        dispatcher.TryEnqueue(() => item.TryApplyProbedSetting(detected, version));
                    }
                    catch (Exception exception)
                    {
                        dispatcher.TryEnqueue(() => item.TryApplyProbeFailure(exception, version));
                    }
                });

                // The stores are keyed services, so ConfigurationStore.CurrentSettingChanged
                // has no subscribers; refresh the counters once all results are applied.
                dispatcher.TryEnqueue(UpdateNavigationBadges);
            });
        }

        private async Task RefreshNeedsAttentionBadgeAsync()
        {
            try
            {
                NeedsAttentionService service = App._host.Services.GetRequiredService<NeedsAttentionService>();
                NeedsAttentionSnapshot snapshot = await service.GetStartupSnapshotAsync();
                DispatcherQueue.TryEnqueue(() => UpdateNeedsAttentionBadge(snapshot.Items.Count));
            }
            catch (Exception exception)
            {
                App.logger.Debug(exception, "[NeedsAttention] Startup badge could not be refreshed.");
            }
        }

        /// <summary>
        /// Updates the navigation badge counters showing enabled/total settings per category.
        /// </summary>
        public void UpdateNavigationBadges()
        {
            try
            {
                var configItems = App._host?.Services?.GetServices<ConfigurationItemViewModel>()?.ToList();
                if (configItems == null || configItems.Count == 0) return;

                UpdateBadgeForTypes(
                    TweaksBadge,
                    TweaksBadgeBorder,
                    configItems,
                    ConfigurationType.TweaksPerformanceSubMenu,
                    ConfigurationType.TweaksNetworkPowerSubMenu,
                    ConfigurationType.TweaksPrivacySubMenu,
                    ConfigurationType.TweaksInterfaceSubMenu);
                UpdateBadgeForType(GeneralBadge, GeneralBadgeBorder, configItems, ConfigurationType.General);
                UpdateBadgeForType(InterfaceBadge, InterfaceBadgeBorder, configItems, ConfigurationType.Interface);
                UpdateBadgeForType(WindowsBadge, WindowsBadgeBorder, configItems, ConfigurationType.Windows);
                UpdateBadgeForType(AdvancedBadge, AdvancedBadgeBorder, configItems, ConfigurationType.Advanced);
                UpdateBadgeForType(SecurityBadge, SecurityBadgeBorder, configItems, ConfigurationType.Security);
                UpdateBadgeForType(TroubleshootingBadge, TroubleshootingBadgeBorder, configItems, ConfigurationType.Troubleshooting);
            }
            catch (Exception ex)
            {
                App.logger?.Warn(ex, "Failed to update navigation badges.");
            }
        }

        private void UpdateBadgeForType(TextBlock badge, Border border, List<ConfigurationItemViewModel> items, ConfigurationType type)
        {
            UpdateBadgeForTypes(badge, border, items, type);
        }

        private void UpdateBadgeForTypes(TextBlock badge, Border border, List<ConfigurationItemViewModel> items, params ConfigurationType[] types)
        {
            var typeItems = items.Where(x => types.Contains(x.Type)).ToList();
            if (typeItems.Count == 0)
            {
                border.Visibility = Visibility.Collapsed;
                return;
            }

            int enabled = typeItems.Count(x => x.CurrentSetting);
            int total = typeItems.Count;
            badge.Text = $"{enabled}/{total}";
            border.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// Gets the window Xaml root for ContentDialogs
        /// </summary>
        /// <returns></returns>
        public XamlRoot GetXamlRoot()
        {
            return this.Content.XamlRoot;
        }

        #region Navigation Control
        /// <summary>
        /// navigates to the correct page when a navigation item is clicked
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="args"></param>
        private void NavigationViewControl_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
        {
            if (_isSynchronizingNavigationSelection || _isNavigating)
            {
                return;
            }

            string selectedItem = args.SelectedItemContainer?.Tag?.ToString();
            if (string.IsNullOrWhiteSpace(selectedItem) ||
                string.Equals(App.CurrentCategory, selectedItem, StringComparison.Ordinal))
            {
                return;
            }

            Type destination = selectedItem switch
            {
                "SettingsPage" => typeof(SettingsPage),
                "SynToolkit.Views.NeedsAttentionPage" => typeof(NeedsAttentionPage),
                "SynToolkit.Views.AudioMixerPage" => typeof(AudioMixerPage),
                "SynToolkit.Views.AppFetchPage" => typeof(AppFetchPage),
                "SynToolkit.Views.UninstallerPage" => typeof(UninstallerPage),
                "SynToolkit.Views.PowerPlansPage" => typeof(PowerPlansPage),
                "SynToolkit.Views.GamesPage" => typeof(GamesPage),
                "SynToolkit.Views.AdjustmentsPage" => typeof(AdjustmentsPage),
                "SynToolkit.Views.GpuPage" => typeof(GpuPage),
                "SynToolkit.Views.DisplayPage" => typeof(DisplayPage),
                "SynToolkit.Views.SpecsPage" => typeof(SpecsPage),
                "SynToolkit.Views.DrivesCleanerPage" => typeof(DrivesCleanerPage),
                "SynToolkit.Views.HomePage" => typeof(HomePage),
                _ => typeof(ConfigPage)
            };

            string previousCategory = App.CurrentCategory;
            App.CurrentCategory = selectedItem;
            if (!Navigate(destination))
            {
                App.CurrentCategory = previousCategory;
                NavigateTo();
            }

            App.XamlRoot = this.Content.XamlRoot;
        }

        /// <summary>
        /// Navigates the ContentFrame to the selected page
        /// </summary>
        /// <param name="tag"></param>
        private bool Navigate(
            Type type,
            NavigationTransitionInfo transitionInfo = null,
            object parameter = null)
        {
            if (type is null || ContentFrame is null || _isNavigating)
            {
                return false;
            }

            if (ContentFrame.SourcePageType == type && type != typeof(ConfigPage) && parameter is null)
            {
                return true;
            }

            try
            {
                _isNavigating = true;
                bool navigated = ContentFrame.Navigate(
                    type,
                    parameter ?? App.CurrentCategory,
                    // Entrance is cheaper than DrillIn: no scaling pass over the new
                    // content, so tab switches don't jank while layout settles.
                    transitionInfo ?? new EntranceNavigationTransitionInfo());
                if (navigated)
                {
                    TrimMainFrameHistory();
                }

                return navigated;
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, $"Navigation to {type.FullName} failed.");
                return false;
            }
            finally
            {
                _isNavigating = false;
            }
        }

        public void NavigateToPage(Type destination, string category, object parameter = null)
        {
            if (destination is null || string.IsNullOrWhiteSpace(category))
            {
                return;
            }

            string previousCategory = App.CurrentCategory;
            App.CurrentCategory = category;
            if (!Navigate(destination, parameter: parameter))
            {
                App.CurrentCategory = previousCategory;
                NavigateTo();
            }
        }

        /// <summary>
        /// Forces a fresh GpuPage instance after display-driver install surface loss,
        /// restoring the prior vendor workspace state.
        /// </summary>
        public void ForceRebuildGpuPage(Models.GpuDrivers.GpuPageUiRestoreState state)
        {
            if (state is null || ContentFrame is null)
            {
                return;
            }

            App.CurrentCategory = "SynToolkit.Views.GpuPage";
            try
            {
                _isNavigating = true;
                ContentFrame.Navigate(
                    typeof(GpuPage),
                    state,
                    new SuppressNavigationTransitionInfo());
                TrimMainFrameHistory();
                NavigateTo();
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "Forced GPU page rebuild failed.");
            }
            finally
            {
                _isNavigating = false;
            }
        }

        private void TrimMainFrameHistory()
        {
            for (int index = 0; index < ContentFrame.BackStack.Count; index++)
            {
                Type pageType = ContentFrame.BackStack[index].SourcePageType;
                if (                    pageType != typeof(AppFetchPage) &&
                    pageType != typeof(UninstallerPage) &&
                    pageType != typeof(PowerPlansPage) &&
                    pageType != typeof(GamesPage) &&
                    pageType != typeof(AdjustmentsPage))
                {
                    continue;
                }

                for (int laterIndex = index + 1; laterIndex < ContentFrame.BackStack.Count; laterIndex++)
                {
                    if (ContentFrame.BackStack[laterIndex].SourcePageType != pageType)
                    {
                        continue;
                    }

                    ContentFrame.BackStack.RemoveAt(index);
                    index--;
                    break;
                }
            }

            while (ContentFrame.BackStack.Count > MaximumMainFrameHistoryEntries)
            {
                ContentFrame.BackStack.RemoveAt(0);
            }
        }

        public void GoBack()
        {
            if (ContentFrame.CanGoBack) ContentFrame.GoBack();
        }
        public void NavigationViewControl_BackRequested(NavigationView sender, NavigationViewBackRequestedEventArgs args)
        {
            if (ContentFrame.CanGoBack) ContentFrame.GoBack();
        }

        private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
        {
            if (e.Parameter is string category && !string.IsNullOrWhiteSpace(category))
            {
                App.CurrentCategory = category;
            }

            App.UpdateDiscordPresence(GetDiscordPresenceState(App.CurrentCategory));
            MarkCurrentTabNewBadgeSeenIfNeeded();
            NavigateTo();
        }

        private static string GetDiscordPresenceState(string category)
        {
            return category switch
            {
                "SynToolkit.Views.HomePage" => "Home",
                "SynToolkit.Views.NeedsAttentionPage" => "Needs Attention",
                "SynToolkit.Views.AudioMixerPage" => "Audio Mixer",
                "SynToolkit.Views.AppFetchPage" => "Installer",
                "SynToolkit.Views.UninstallerPage" => "Uninstaller",
                "SynToolkit.Views.PowerPlansPage" => "Power Plans",
                "SynToolkit.Views.GamesPage" => "Games",
                "SynToolkit.Views.AdjustmentsPage" => "Adjustments",
                "SynToolkit.Views.GpuPage" => "GPU",
                "SynToolkit.Views.DisplayPage" => "Display",
                "SynToolkit.Views.SpecsPage" => "Specs",
                "SynToolkit.Views.DrivesCleanerPage" => "Drives Cleaner",
                "Tweaks" => "Tweaks",
                "General" => "General Configuration",
                "Interface" => "Interface Tweaks",
                "Windows" => "Windows Settings",
                "Advanced" => "Advanced Configuration",
                "Security" => "Security",
                "Troubleshooting" => "Restoration",
                "SettingsPage" => "Settings",
                _ => "Configuring Windows"
            };
        }

        private void ContentFrame_NavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            App.logger.Error(e.Exception, $"The content frame could not navigate to {e.SourcePageType?.FullName ?? "an unknown page"}.");
            e.Handled = true;
            NavigateTo();
        }

        private void NavigateTo()
        {
            if (ContentFrame is null || NavigationViewControl is null)
            {
                return;
            }

            NavigationViewControl.IsBackEnabled = ContentFrame.CanGoBack;
            NavigationViewControl.Header = null;

            if (ContentFrame.SourcePageType == typeof(Views.SettingsPage))
            {
                NavigationViewItem settingsItem = NavigationViewControl.FooterMenuItems
                    .OfType<NavigationViewItem>()
                    .FirstOrDefault(n => string.Equals(n.Tag?.ToString(), "SettingsPage", StringComparison.Ordinal));
                SynchronizeNavigationSelection(settingsItem);
                return;
            }
            if (ContentFrame.SourcePageType != typeof(Views.SubSection))
            {
                NavigationViewItem matchingItem = NavigationViewControl.MenuItems
                    .OfType<NavigationViewItem>()
                    .FirstOrDefault(n => string.Equals(
                        n.Tag?.ToString(),
                        App.CurrentCategory,
                        StringComparison.Ordinal));
                if (matchingItem is null)
                {
                    App.logger.Error($"No matching NavigationViewItem found for category: {App.CurrentCategory}");
                    return;
                }

                SynchronizeNavigationSelection(matchingItem);
            }
        }

        private void SynchronizeNavigationSelection(NavigationViewItem item)
        {
            if (item is null || ReferenceEquals(NavigationViewControl.SelectedItem, item))
            {
                return;
            }

            try
            {
                _isSynchronizingNavigationSelection = true;
                NavigationViewControl.SelectedItem = item;
            }
            finally
            {
                _isSynchronizingNavigationSelection = false;
            }
        }
        #endregion Navigation Control

        private void AppTitleBar_PaneToggleRequested(Microsoft.UI.Xaml.Controls.TitleBar sender, object args)
        {
            NavigationViewControl.IsPaneOpen = !NavigationViewControl.IsPaneOpen;
        }


        /// <summary>
        /// Creates a ContentDialog with the required type
        /// </summary>
        /// <param name="type">type of content dialog</param>
        /// <exception cref="Exception"></exception>
        public async Task ContentDialogContoller(string type)
        {
            try
            {
                await ContentDialogCoreAsync(type);
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "[UI] A content dialog could not be shown.");
            }
        }

        private async Task ContentDialogCoreAsync(string type)
        {
            string title = "", desc = "", primBtnTxt = "";
            ICommand command = null;

            switch (type)
            {
                case "newUpdate":
                    title = App.GetValueFromItemList("NewUpdate");
                    desc = App.GetValueFromItemList("NewUpdateDesc");
                    primBtnTxt = App.GetValueFromItemList("Yes");
                    command = new AsyncRelayCommand(SynToolkitUpdateHelper.InstallUpdateAsync);
                    break;
                case "restartApp":
                    title = App.GetValueFromItemList("RestartApp");
                    desc = App.GetValueFromItemList("RestartAppDesc");
                    primBtnTxt = App.GetValueFromItemList("RestartAppBtn");
                    command = new RelayCommand(ComputerStateHelper.RestartApp);
                    break;
                case "restart":
                    title = App.GetValueFromItemList("RestartPC");
                    desc = App.GetValueFromItemList("RestartPCDesc");
                    primBtnTxt = App.GetValueFromItemList("RestartAppBtn");
                    command = new RelayCommand(ComputerStateHelper.RestartComputer);
                    break;
                case "logoff":
                    title = App.GetValueFromItemList("RelogApply");
                    desc = App.GetValueFromItemList("RelogApplyDesc");
                    primBtnTxt = App.GetValueFromItemList("RelogBtn");
                    command = new RelayCommand(ComputerStateHelper.LogOffComputer);
                    break;
                case "restartExplorer":
                    title = App.GetValueFromItemList("RestartExplorer");
                    desc = App.GetValueFromItemList("RestartExplorerDesc");
                    primBtnTxt = App.GetValueFromItemList("RestartExplorerBtn");
                    command = new RelayCommand(() =>
                    {
                        try
                        {
                            CommandPromptHelper.RestartExplorer();
                        }
                        catch (Exception exception)
                        {
                            App.logger.Error(exception, "[UI] Restart Explorer failed.");
                        }
                    });
                    break;
                default:
                    throw new Exception("ContentDialog type was not set or does not match any possible type");
            }
            await DispatcherQueue.EnqueueAsync(() =>
            {
                ContentDialog dialog = new ContentDialog();

                // XamlRoot must be set in the case of a ContentDialog running in a Desktop app
                dialog.XamlRoot = App.XamlRoot;
                dialog.Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style;
                dialog.Title = title;
                dialog.Content = desc;
                dialog.PrimaryButtonText = primBtnTxt;
                dialog.CloseButtonText = App.GetValueFromItemList("Later");
                dialog.DefaultButton = ContentDialogButton.Primary;
                dialog.PrimaryButtonCommand = command;

                try
                {
                    var result = dialog.ShowAsync();
                }
                catch
                { App.logger.Error("Program tried to open more than one ContentDialog"); }
            });
        }

        /// <summary>
        /// Sets the window position and size
        /// </summary>
        private void ApplyWindowIcon()
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "assets", "logo", "SynToolkit.ico");
            if (File.Exists(iconPath))
            {
                AppWindow.SetIcon(iconPath);
            }
        }

        /// <summary>
        /// Ctrl+F jumps to the title-bar search from anywhere in the app.
        /// </summary>
        private void RegisterSearchShortcut()
        {
            KeyboardAccelerator accelerator = new()
            {
                Key = global::Windows.System.VirtualKey.F,
                Modifiers = global::Windows.System.VirtualKeyModifiers.Control,
            };
            accelerator.Invoked += (_, args) =>
            {
                FocusSearchBox();
                args.Handled = true;
            };
            RootGrid.KeyboardAccelerators.Add(accelerator);

            // Accelerators registered on the window root are not always reached, so the
            // bubbling key event is the backstop that makes Ctrl+F dependable.
            RootGrid.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnRootKeyDown), true);
        }

        private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != global::Windows.System.VirtualKey.F)
            {
                return;
            }

            var control = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(global::Windows.System.VirtualKey.Control);
            if (!control.HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down))
            {
                return;
            }

            FocusSearchBox();
            e.Handled = true;
        }

        private void FocusSearchBox()
        {
            SearchBox.Focus(FocusState.Keyboard);
        }

        /// <summary>
        /// Switches the seasonal winter decoration on or off without a restart.
        /// </summary>
        public void ApplyWinterTheme(bool enabled)
        {
            WinterBackdropLayer.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            WinterTitleBadge.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SetWindowPosSize()
        {
            int screenWidth = GetSystemMetrics(SM_CXSCREEN);
            int screenHeight = GetSystemMetrics(SM_CYSCREEN);
            int width, height;
            bool usingSavedSize;
            try
            {
                width = int.Parse((string)RegistryHelper.GetValue(@"HKLM\SOFTWARE\SynToolkit", "AppWidth"));
                height = int.Parse((string)RegistryHelper.GetValue(@"HKLM\SOFTWARE\SynToolkit", "AppHeight"));
                if (width < PersistableMinimumWidth || height < PersistableMinimumHeight)
                {
                    throw new FormatException(
                        $"Saved window dimensions {width}x{height} are below the persistable minimum {PersistableMinimumWidth}x{PersistableMinimumHeight}.");
                }

                usingSavedSize = true;
            }
            catch (Exception ex)
            {
                width = DefaultWindowWidth;
                height = DefaultWindowHeight;
                usingSavedSize = false;
                App.logger.Warn("Window size values were incorrect. Using in-memory defaults for this launch.\n\n" + ex.Message);
            }

            if (!usingSavedSize)
            {
                if (screenWidth != 1920)
                {
                    width = (int)Math.Round((screenWidth / 1920d) * DefaultWindowWidth);
                }
                if (screenHeight != 1080)
                {
                    height = (int)Math.Round((screenHeight / 1080d) * DefaultWindowHeight);
                }
            }

            int maxWidth = Math.Max(MinimumWindowWidth, screenWidth);
            int maxHeight = Math.Max(MinimumWindowHeight, screenHeight);
            width = Math.Clamp(width, MinimumWindowWidth, maxWidth);
            height = Math.Clamp(height, MinimumWindowHeight, maxHeight);

            double centerX = (screenWidth - width) / 2;
            double centerY = (screenHeight - height) / 2;

            AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
            this.Move((int)centerX, (int)centerY);
        }
        /// <summary>
        /// Formats a double into an int 
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        private int FormatDoubleInt(double value)
        {
            string valueString = value.ToString();
            string[] valueArr = valueString.Split('.');
            return int.Parse(valueArr[0]);
        }

        public void GetWindowSize(out int width, out int height)
        {
            width = AppWindow.Size.Width;
            height = AppWindow.Size.Height;
        }

        internal bool IsPersistableWindowSize(int width, int height) =>
            width >= PersistableMinimumWidth && height >= PersistableMinimumHeight;

        //[DllImport("user32.dll", SetLastError = true)]
        //private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        private const int SM_CXSCREEN = 0;
        private const int SM_CYSCREEN = 1;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        int timesClicked;
        private void NavigationPaneButton_Click(object sender, RoutedEventArgs e)
        {
            if (timesClicked == 10)
            {
                App.f_window = new FWindow();
                App.f_window.Activate();
                timesClicked = 0;
            }
            else
            {
                timesClicked++;
            }
        }

        #region Search experiment
        /// <summary>
        /// Placeholder row shown when nothing matches; it must never navigate.
        /// </summary>
        private static readonly string NoSearchResultsPlaceholder = App.GetValueFromItemList("Search_NoResults");

        private void AutoSuggestBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
        {
            ActivateSearchResult(args.SelectedItem?.ToString());
        }

        private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        {
            if (args.ChosenSuggestion is string chosen)
            {
                ActivateSearchResult(chosen);
                return;
            }

            // Enter without picking a row: open the first match so typing a
            // setting name and pressing Enter is enough.
            if (sender.ItemsSource is System.Collections.IEnumerable suggestions)
            {
                ActivateSearchResult(suggestions.Cast<object>().FirstOrDefault() as string);
            }
        }

        private void ActivateSearchResult(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name == NoSearchResultsPlaceholder)
            {
                return;
            }

            var configItem = RootList.Where(item => item.Name == name).FirstOrDefault();
            if (configItem is null) return;
            
            string type = configItem.Type.ToString();
            if (configItem is not null)
            {
                // Search bar logic. WIP.
                if (type.Contains("SubMenu"))
                {
                    SettingsCard settingCard = new SettingsCard();
                    try
                    {
                        IEnumerable<ConfigurationSubMenuViewModel> items = App._host.Services.GetServices<ConfigurationSubMenuViewModel>();
                        ConfigurationSubMenuViewModel itemViewModel = items.Where(vm => vm.Key == type).First();
                        ConfigurationSubMenuViewModel rootItemViewModel = null;
                        DataTemplate template = new DataTemplate();
                        ObservableCollection<Folder> folders = new ObservableCollection<Folder>();
                        while (type.Contains("SubMenu"))
                        {
                            string itemViewModelType = itemViewModel.Type.ToString();
                            folders.Add(new Folder() { Name = itemViewModel.Name });
                            if (rootItemViewModel is null) rootItemViewModel = items.Where(vm => vm.Key == type).First();
                            if (itemViewModelType.Contains("SubMenu"))
                            {
                                type = itemViewModelType;
                                itemViewModel = items.Where(vm => vm.Key == type).First();
                                configItem = itemViewModel;
                            }
                            else
                            {
                                folders.Add(new Folder() { Name = itemViewModelType });
                                type = itemViewModelType;
                            }
                        }
                    //folders.Remove(folders.First());
                    // Set the item key to highlight after navigation
                    App.SearchHighlightItemKey = configItem.Key;
                    
                    ContentFrame.Navigate(typeof(SubSection), new Tuple<ConfigurationSubMenuViewModel, DataTemplate, object>
                        (rootItemViewModel, template, new ObservableCollection<Folder>(folders.Reverse())), new SlideNavigationTransitionInfo()
                        { Effect = SlideNavigationTransitionEffect.FromRight });
                    }
                    catch (Exception ex)
                    {
                        App.logger.Error(ex.Message + ": An exception was thrown when trying to open a submenu:\n\n" + ex.InnerException);
                    }
                }
                else
                {
                    // Set the item key to highlight after navigation
                    App.SearchHighlightItemKey = configItem.Key;
                    
                    NavigationViewControl.SelectedItem = NavigationViewControl.MenuItems
                                    .OfType<NavigationViewItem>()
                                    .First(n => n.Tag.Equals(configItem.Type.ToString()));
                    App.CurrentCategory = configItem.Type.ToString();
                    Navigate(typeof(Views.ConfigPage));
                }
            }
            
            // Clear the search box after selection
            SearchBox.Text = string.Empty;
        }

        private void AutoSuggestBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            // Since selecting an item will also change the text,
            // only listen to changes caused by user entering text.
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            {
                var suitableItems = new List<string>();
                var splitText = sender.Text.ToLower().Split(" ");
                foreach (var viewModel in RootList)
                {
                    var found = splitText.All((key) =>
                    {
                        return viewModel.Name.ToLower().Contains(key);
                    });
                    if (found)
                    {
                        suitableItems.Add(viewModel.Name);
                    }
                }
                if (suitableItems.Count == 0)
                {
                    suitableItems.Add(NoSearchResultsPlaceholder);
                }
                sender.ItemsSource = suitableItems;
            }
        }
        #endregion Search experiment
    }
}
