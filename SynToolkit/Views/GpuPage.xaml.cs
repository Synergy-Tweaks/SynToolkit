#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using SynToolkit.Models.GpuDrivers;
using SynToolkit.Services.GpuDrivers;
using SynToolkit.Services.NvidiaProfileInspector;
using SynToolkit.Utils;
using SynToolkit.ViewModels;
using ToggleSwitchBehavior = SynToolkit.ToggleSwitchBehavior;

namespace SynToolkit.Views
{
    public sealed partial class GpuPage : Page
    {
        private const string NipFileFilter = "NVIDIA Profile Inspector profiles (*.nip)|*.nip|All files (*.*)|*.*";
        private const string AmdInstallerFilter = "AMD Adrenalin installer (*.exe)|*.exe|All files (*.*)|*.*";
        private readonly GpuPageViewModel _viewModel;
        private readonly PropertyChangedEventHandler _viewModelPropertyChangedHandler;
        private bool _isViewModelPropertyChangedSubscribed;
        private int _currentTabIndex;
        private int _mainTabIndex;
        private GpuPageUiRestoreState? _pendingRestore;

        public GpuPage()
        {
            InitializeComponent();
            _viewModel = App._host.Services.GetRequiredService<GpuPageViewModel>();
            DataContext = _viewModel;
            _viewModelPropertyChangedHandler = ViewModel_PropertyChanged;
            Loaded += GpuPage_Loaded;
            Unloaded += GpuPage_Unloaded;
            SwitchVendorTab(0);
            SwitchMainTab(0);
            UpdateVendorPanelVisibility();
            RefreshDebloatLists();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (e.Parameter is GpuPageUiRestoreState state)
            {
                _pendingRestore = state;
            }
        }

        private async void GpuPage_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_isViewModelPropertyChangedSubscribed)
            {
                _viewModel.PropertyChanged += _viewModelPropertyChangedHandler;
                _isViewModelPropertyChangedSubscribed = true;
            }

            BundledProfilesComboBox.PlaceholderText = App.GetValueFromItemList("GpuPage_NoBundledProfiles");

            await _viewModel.LoadGpuDevicesAsync();
            await _viewModel.Tuner.LoadAsync();

            if (_pendingRestore is not null)
            {
                GpuPageUiRestoreState restore = _pendingRestore;
                _pendingRestore = null;
                await _viewModel.RestoreUiStateAsync(restore);
                SwitchVendorTab(restore.TabIndex);
                SwitchMainTab(restore.MainTabIndex);
            }
            else
            {
                SwitchMainTab(_mainTabIndex);
            }

            UpdateVendorPanelVisibility();
            RefreshDebloatLists();
        }

        private void GpuPage_Unloaded(object sender, RoutedEventArgs e)
        {
            _viewModel.Tuner.StopPolling();
            if (_isViewModelPropertyChangedSubscribed)
            {
                _viewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
                _isViewModelPropertyChangedSubscribed = false;
            }
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(GpuPageViewModel.SelectedVendor) ||
                e.PropertyName == nameof(GpuPageViewModel.SelectedGpuDevice))
            {
                UpdateVendorPanelVisibility();
            }
            else if (e.PropertyName == nameof(GpuPageViewModel.PreparedPackage) ||
                     e.PropertyName == nameof(GpuPageViewModel.SelectedDebloatModeText))
            {
                RefreshDebloatLists();
            }
        }

        private async void SwitchMainTab(int mainTabIndex)
        {
            _mainTabIndex = mainTabIndex;
            Style activeStyle = (Style)Resources["BreadcrumbTabActive"];
            Style inactiveStyle = (Style)Resources["BreadcrumbTabInactive"];
            TuningMainTabButton.Style = mainTabIndex == 0 ? activeStyle : inactiveStyle;
            AmdMainTabButton.Style = mainTabIndex == 1 ? activeStyle : inactiveStyle;
            NvidiaMainTabButton.Style = mainTabIndex == 2 ? activeStyle : inactiveStyle;
            TuningPanel.Visibility = mainTabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            VendorLandingPanel.Visibility = Visibility.Collapsed;
            VendorWorkspacePanel.Visibility = mainTabIndex == 0 ? Visibility.Collapsed : Visibility.Visible;

            if (mainTabIndex == 0)
            {
                _viewModel.Tuner.StartPolling();
            }
            else
            {
                _viewModel.Tuner.StopPolling();
            }

            if (mainTabIndex == 1)
            {
                await EnterVendorWorkspaceAsync(GpuVendorSelection.AMD);
            }
            else if (mainTabIndex == 2)
            {
                await EnterVendorWorkspaceAsync(GpuVendorSelection.NVIDIA);
            }
        }

        private void TuningMainTab_Click(object sender, RoutedEventArgs e) => SwitchMainTab(0);
        private void AmdMainTab_Click(object sender, RoutedEventArgs e) => SwitchMainTab(1);
        private void NvidiaMainTab_Click(object sender, RoutedEventArgs e) => SwitchMainTab(2);

        private async void TunerGpuComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (TunerGpuComboBoxSafeSelected() is SynToolkit.Models.GpuTuning.GpuTuningDevice device)
            {
                await _viewModel.Tuner.SelectDeviceAsync(device);
            }
        }

        private SynToolkit.Models.GpuTuning.GpuTuningDevice? TunerGpuComboBoxSafeSelected()
        {
            return _viewModel.Tuner.SelectedDevice;
        }

        private void CustomPreset_Click(object sender, RoutedEventArgs e) => _viewModel.Tuner.ApplyPreset(SynToolkit.Models.GpuTuning.GpuTunerPreset.Custom);
        private async void StockPreset_Click(object sender, RoutedEventArgs e) => await _viewModel.Tuner.ResetToStockAsync();
        private async void TunerApply_Click(object sender, RoutedEventArgs e) => await _viewModel.Tuner.ApplyAsync();
        private async void TunerReset_Click(object sender, RoutedEventArgs e) => await _viewModel.Tuner.ResetToStockAsync();
        private void TunerSaveProfile_Click(object sender, RoutedEventArgs e) => _viewModel.Tuner.SaveProfile();
        private async void TunerKeep_Click(object sender, RoutedEventArgs e) => await _viewModel.Tuner.KeepAsync();
        private async void TunerRevert_Click(object sender, RoutedEventArgs e) => await _viewModel.Tuner.RevertAsync();
        private async void TunerCheckAgain_Click(object sender, RoutedEventArgs e) => await _viewModel.Tuner.CheckAgainAsync();

        private void TunerOpenPowerPlans_Click(object sender, RoutedEventArgs e)
        {
            if (App.m_window is MainWindow mainWindow)
            {
                mainWindow.NavigateToPage(typeof(PowerPlansPage), "SynToolkit.Views.PowerPlansPage");
            }
        }

        private async void TunerGetDriver_Click(object sender, RoutedEventArgs e)
        {
            if (_viewModel.HasAmdGpu)
            {
                SwitchMainTab(1);
                return;
            }

            if (_viewModel.HasNvidiaGpu)
            {
                SwitchMainTab(2);
                return;
            }

            await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:windowsupdate"));
        }

        private void UpdateVendorPanelVisibility()
        {
            bool showWorkspace = _mainTabIndex != 0;
            VendorLandingPanel.Visibility = Visibility.Collapsed;
            VendorWorkspacePanel.Visibility = showWorkspace ? Visibility.Visible : Visibility.Collapsed;
            TuningPanel.Visibility = _mainTabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            NvidiaOverviewExtrasPanel.Visibility = _viewModel.IsNvidiaVendorSelected ? Visibility.Visible : Visibility.Collapsed;
            AmdManualImportCard.Visibility = _viewModel.IsAmdVendorSelected ? Visibility.Visible : Visibility.Collapsed;
            AmdTweaksOverviewCard.Visibility = _viewModel.IsAmdVendorSelected ? Visibility.Visible : Visibility.Collapsed;
            AmdTweaksTabChevron.Visibility = _viewModel.IsAmdVendorSelected ? Visibility.Visible : Visibility.Collapsed;
            AmdTweaksTabButton.Visibility = _viewModel.IsAmdVendorSelected ? Visibility.Visible : Visibility.Collapsed;
            NvidiaTweaksOverviewCard.Visibility = _viewModel.IsNvidiaVendorSelected ? Visibility.Visible : Visibility.Collapsed;
            NvidiaTweaksTabChevron.Visibility = _viewModel.IsNvidiaVendorSelected ? Visibility.Visible : Visibility.Collapsed;
            NvidiaTweaksTabButton.Visibility = _viewModel.IsNvidiaVendorSelected ? Visibility.Visible : Visibility.Collapsed;
            if ((!_viewModel.IsAmdVendorSelected && _currentTabIndex == 3) ||
                (!_viewModel.IsNvidiaVendorSelected && _currentTabIndex == 4))
            {
                SwitchVendorTab(0);
            }
        }

        private void SwitchVendorTab(int tabIndex)
        {
            // Shared indices: Overview=0, Debloat=1, Removal=2, AMD Tweaks=3, NVIDIA Tweaks=4
            if (tabIndex == 3 && !_viewModel.IsAmdVendorSelected)
            {
                tabIndex = 0;
            }
            else if (tabIndex == 4 && !_viewModel.IsNvidiaVendorSelected)
            {
                tabIndex = 0;
            }

            _currentTabIndex = tabIndex;
            OverviewPanel.Visibility = tabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            DebloatPanel.Visibility = tabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            RemovalPanel.Visibility = tabIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
            AmdTweaksPanel.Visibility = tabIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
            NvidiaTweaksPanel.Visibility = tabIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
            AmdTweaksWarningBanner.IsOpen = tabIndex == 3;
            AmdTweaksUnavailableBanner.IsOpen = tabIndex == 3 && _viewModel.NoAmdGpuDetected;
            NvidiaTweaksWarningBanner.IsOpen = tabIndex == 4;

            Style activeStyle = (Style)Resources["BreadcrumbTabActive"];
            Style inactiveStyle = (Style)Resources["BreadcrumbTabInactive"];
            OverviewTabButton.Style = tabIndex == 0 ? activeStyle : inactiveStyle;
            DebloatTabButton.Style = tabIndex == 1 ? activeStyle : inactiveStyle;
            RemovalTabButton.Style = tabIndex == 2 ? activeStyle : inactiveStyle;
            AmdTweaksTabButton.Style = tabIndex == 3 ? activeStyle : inactiveStyle;
            NvidiaTweaksTabButton.Style = tabIndex == 4 ? activeStyle : inactiveStyle;

            if (tabIndex == 3)
            {
                RefreshAmdTweakStates();
            }
            else if (tabIndex == 4)
            {
                EnsureNvidiaTweaksPageHosted();
            }
        }

        private void EnsureNvidiaTweaksPageHosted()
        {
            if (NvidiaTweaksFrame.Content is null)
            {
                NvidiaTweaksFrame.Navigate(typeof(NvidiaPerformanceTweaksPage));
            }
        }

        private void RefreshAmdTweakStates()
        {
            _ = RefreshAmdTweakStatesAsync();
        }

        private async Task RefreshAmdTweakStatesAsync()
        {
            try
            {
                await Task.WhenAll(_viewModel.AmdGpuTweaks.Select(item => item.RefreshCurrentSettingAsync()));
            }
            catch (Exception exception)
            {
                App.logger.Warn(exception, "[GPU] AMD tweak states could not be refreshed.");
            }
        }

        private async Task EnterVendorWorkspaceAsync(GpuVendorSelection vendor)
        {
            _viewModel.SelectVendor(vendor);
            UpdateVendorPanelVisibility();
            SwitchVendorTab(0);
            await _viewModel.LoadDriversAsync();
        }

        private async void AmdVendorCard_Click(object sender, RoutedEventArgs e) => await EnterVendorWorkspaceAsync(GpuVendorSelection.AMD);
        private async void NvidiaVendorCard_Click(object sender, RoutedEventArgs e) => await EnterVendorWorkspaceAsync(GpuVendorSelection.NVIDIA);

        private void BackToLandingPage_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.ReturnToLandingPage();
            UpdateVendorPanelVisibility();
        }

        private void OverviewTab_Click(object sender, RoutedEventArgs e) => SwitchVendorTab(0);
        private void DebloatTab_Click(object sender, RoutedEventArgs e) => SwitchVendorTab(1);
        private void RemovalTab_Click(object sender, RoutedEventArgs e) => SwitchVendorTab(2);
        private void AmdTweaksTab_Click(object sender, RoutedEventArgs e) => SwitchVendorTab(3);
        private void NvidiaTweaksTab_Click(object sender, RoutedEventArgs e) => SwitchVendorTab(4);

        private void AmdTweaksOverviewCard_Click(object sender, RoutedEventArgs e) => SwitchVendorTab(3);
        private void NvidiaTweaksOverviewCard_Click(object sender, RoutedEventArgs e) => SwitchVendorTab(4);

        private void AmdTweakToggle_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is ToggleSwitch toggleSwitch)
            {
                toggleSwitch.Toggled -= ToggleSwitchBehavior.OnToggled;
                toggleSwitch.Toggled += ToggleSwitchBehavior.OnToggled;
            }
        }

        private async void GpuDeviceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_viewModel.SelectedVendor == GpuVendorSelection.None)
            {
                return;
            }

            await _viewModel.LoadDriversAsync();
        }

        private async void RefreshDriversButton_Click(object sender, RoutedEventArgs e) => await _viewModel.LoadDriversAsync();

        private async void PrepareDriverButton_Click(object sender, RoutedEventArgs e)
        {
            await _viewModel.PrepareSelectedDriverAsync();
            RefreshDebloatLists();
            SwitchVendorTab(1);
        }

        private async void InstallPreparedDriverButton_Click(object sender, RoutedEventArgs e)
        {
            await _viewModel.LaunchPreparedInstallAsync();
            if (!_viewModel.HasError)
            {
                ArmUiRecoveryAfterDriverInstall();
            }
        }

        private async void ReloadPreparedPackageButton_Click(object sender, RoutedEventArgs e)
        {
            await _viewModel.ReloadPreparedPackageAsync();
            RefreshDebloatLists();
        }

        private async void ImportAmdInstallerMenuItem_Click(object sender, RoutedEventArgs e)
        {
            IntPtr windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(App.m_window);
            string? filePath = NativeFileDialogHelper.ShowOpenFileDialog(windowHandle, AmdInstallerFilter);
            if (filePath is null)
            {
                return;
            }

            await _viewModel.ImportAmdInstallerAsync(filePath);
            if (_viewModel.HasError)
            {
                return;
            }

            RefreshDebloatLists();
            SwitchVendorTab(1);
        }

        private async void ImportAmdFolderMenuItem_Click(object sender, RoutedEventArgs e)
        {
            IntPtr windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(App.m_window);
            string? folderPath = NativeFileDialogHelper.ShowFolderBrowserDialog(
                windowHandle,
                App.GetValueFromItemList("GpuPage_ImportFolderDialogDescription"));
            if (folderPath is null)
            {
                return;
            }

            await _viewModel.ImportAmdExtractedFolderAsync(folderPath);
            if (_viewModel.HasError)
            {
                return;
            }

            RefreshDebloatLists();
            SwitchVendorTab(1);
        }

        private void ArmUiRecoveryAfterDriverInstall()
        {
            GpuUiRecoveryCoordinator.Arm(
                DispatcherQueue,
                captureState: () =>
                {
                    if (_mainTabIndex == 0 && _viewModel.SelectedVendor == GpuVendorSelection.None)
                        return _viewModel.CaptureUiState(_currentTabIndex, _mainTabIndex);

                    if (_viewModel.SelectedVendor == GpuVendorSelection.None)
                        return null;

                    return _viewModel.CaptureUiState(_currentTabIndex, _mainTabIndex);
                },
                rebuild: state =>
                {
                    if (App.m_window is MainWindow mainWindow)
                        mainWindow.ForceRebuildGpuPage(state);
                });
        }

        private void DebloatModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _viewModel.RefreshDebloatComponentsForSelectedMode();
            RefreshDebloatLists();
        }

        private void RefreshDebloatLists()
        {
            List<GpuPackageComponent> components = _viewModel.DebloatComponents.ToList();
            PackageComponentsItemsControl.ItemsSource = components.Where(component => component.Kind == GpuPackageComponentKind.Package).ToList();
            ScheduledTaskComponentsItemsControl.ItemsSource = components.Where(component => component.Kind == GpuPackageComponentKind.ScheduledTask).ToList();
            DisplayComponentsItemsControl.ItemsSource = components.Where(component => component.Kind == GpuPackageComponentKind.DisplayDriver).ToList();
            FolderComponentsItemsControl.ItemsSource = components.Where(component => component.Kind == GpuPackageComponentKind.Folder).ToList();
        }

        private async void RunRemovalButton_Click(object sender, RoutedEventArgs e)
        {
            await _viewModel.RunRemovalAsync();
            if (!_viewModel.HasCompletedRemoval)
            {
                return;
            }

            ContentDialog dialog = new()
            {
                XamlRoot = XamlRoot,
                Style = Microsoft.UI.Xaml.Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = App.GetValueFromItemList("GpuPage_RebootDialogTitle"),
                Content = App.GetValueFromItemList("GpuPage_RebootDialogContent"),
                PrimaryButtonText = App.GetValueFromItemList("GpuPage_RebootNow"),
                CloseButtonText = App.GetValueFromItemList("GpuPage_RebootDialogLater"),
                DefaultButton = ContentDialogButton.Primary
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await _viewModel.RebootAfterRemovalAsync();
            }
        }

        private async void RebootNowButton_Click(object sender, RoutedEventArgs e)
        {
            await _viewModel.RebootAfterRemovalAsync();
        }

        private async void BrowseNipFileButton_Click(object sender, RoutedEventArgs e)
        {
            IntPtr windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(App.m_window);
            string? filePath = NativeFileDialogHelper.ShowOpenFileDialog(windowHandle, NipFileFilter);
            if (filePath is not null)
            {
                await _viewModel.LoadNipFileAsync(filePath);
            }
        }

        private async void ApplyNvidiaProfilesButton_Click(object sender, RoutedEventArgs e)
        {
            ContentDialog confirmation = new()
            {
                XamlRoot = XamlRoot,
                Style = Microsoft.UI.Xaml.Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = App.GetValueFromItemList("GpuPage_ApplyProfilesDialogTitle"),
                Content = App.GetValueFromItemList("GpuPage_ApplyProfilesDialogContent"),
                PrimaryButtonText = App.GetValueFromItemList("GpuPage_ApplyProfilesDialogPrimary"),
                CloseButtonText = App.GetValueFromItemList("GpuPage_ApplyProfilesDialogClose"),
                DefaultButton = ContentDialogButton.Close
            };

            if (await confirmation.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            await _viewModel.ApplyNvidiaProfilesAsync();
        }

        private async void ExportLoadedProfilesButton_Click(object sender, RoutedEventArgs e)
        {
            IntPtr windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(App.m_window);
            string suggestedFileName = string.IsNullOrWhiteSpace(_viewModel.NipFilePath) ? "NVIDIA Profiles.nip" : System.IO.Path.GetFileName(_viewModel.NipFilePath);
            string? filePath = NativeFileDialogHelper.ShowSaveFileDialog(windowHandle, NipFileFilter, suggestedFileName);
            if (filePath is not null)
            {
                await _viewModel.ExportLoadedProfilesAsync(filePath);
            }
        }

        private async void LoadBundledProfileButton_Click(object sender, RoutedEventArgs e)
        {
            if (BundledProfilesComboBox.SelectedItem is BundledNvidiaProfileFile selected)
            {
                await _viewModel.LoadBundledProfileAsync(selected);
            }
        }

        private void AddNewSettingButton_Click(object sender, RoutedEventArgs e) => _viewModel.AddNewSettingRow();

        private void RemoveNewSettingButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: NvidiaProfileSetting setting })
            {
                _viewModel.RemoveNewSettingRow(setting);
            }
        }

        private async void ExportNewProfileButton_Click(object sender, RoutedEventArgs e)
        {
            IntPtr windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(App.m_window);
            string suggestedFileName = string.IsNullOrWhiteSpace(_viewModel.NewProfileName) ? "Custom NVIDIA Profile.nip" : $"{_viewModel.NewProfileName}.nip";
            string? filePath = NativeFileDialogHelper.ShowSaveFileDialog(windowHandle, NipFileFilter, suggestedFileName);
            if (filePath is not null)
            {
                await _viewModel.ExportNewProfileAsync(filePath);
            }
        }
    }
}
