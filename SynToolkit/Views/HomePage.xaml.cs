using SynToolkit.Models;
using SynToolkit.Services;
using SynToolkit.Utils;
using SynToolkit.ViewModels;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.WinUI.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace SynToolkit.Views
{
    public sealed partial class HomePage : Page
    {
        private const int MaximumAttentionItems = 3;

        private HomePageViewModel _viewModel;
        private List<IConfigurationItem> _configurationItems;
        private bool _hasStartedReleaseNotesLoad;
        private CancellationTokenSource _lifetimeCancellation = new();

        public HomePage()
        {
            OperatingSystem os = Environment.OSVersion;

            //RecentTogglesHelper.LoadRecentToggles();
            this.InitializeComponent();
            _viewModel = App._host.Services.GetRequiredService<HomePageViewModel>();
            this.DataContext = _viewModel;
            LoadText();
            LoadFavorites();
            Loaded += HomePage_Loaded;
            Unloaded += HomePage_Unloaded;

            ProfilesListView.ItemsSource = _viewModel.ProfilesList;
            ProfilesListView.SelectedItem = _viewModel.ProfileSelected;
        }

        private async void HomePage_Loaded(object sender, RoutedEventArgs e)
        {
            App.logger.Info("[Startup] HomePage loaded (+{0} ms)", App.StartupClock.ElapsedMilliseconds);
            if (_lifetimeCancellation.IsCancellationRequested)
            {
                _lifetimeCancellation.Dispose();
                _lifetimeCancellation = new CancellationTokenSource();
            }

            if (!_hasStartedReleaseNotesLoad)
            {
                _hasStartedReleaseNotesLoad = true;
                _ = LoadReleaseNotesAsync(_lifetimeCancellation.Token);
            }

            RecentTweaksPanel.Activate();
            await LoadAttentionAsync(service => service.GetHomeSnapshotAsync(_lifetimeCancellation.Token));
        }

        private static Visibility ShowWhen(int count, bool empty) =>
            (count == 0) == empty ? Visibility.Visible : Visibility.Collapsed;

        private void HomePage_Unloaded(object sender, RoutedEventArgs e) => _lifetimeCancellation.Cancel();

        private async Task LoadAttentionAsync(Func<NeedsAttentionService, Task<NeedsAttentionSnapshot>> getSnapshot)
        {
            AttentionProgress.Visibility = Visibility.Visible;
            AttentionReadyCard.Visibility = Visibility.Collapsed;
            StatusText.Text = App.GetValueFromItemList("Home_StatusChecking");
            try
            {
                NeedsAttentionSnapshot snapshot = await getSnapshot(App._host.Services.GetRequiredService<NeedsAttentionService>());
                ShowAttention(snapshot);
            }
            catch (OperationCanceledException) { /* refresh cancelled when the page closed */ }
            catch (Exception exception)
            {
                App.logger.Warn(exception, "[NeedsAttention] Home could not refresh the attention list.");
                StatusText.Text = App.GetValueFromItemList("NeedsAttention_RefreshFailed");
            }
            finally
            {
                AttentionProgress.Visibility = Visibility.Collapsed;
            }
        }

        private void ShowAttention(NeedsAttentionSnapshot snapshot)
        {
            int count = snapshot.Items.Count;
            AttentionItemsControl.ItemsSource = snapshot.Items.Take(MaximumAttentionItems).ToList();
            StatusText.Text = count == 0
                ? App.GetValueFromItemList("Home_StatusReady")
                : string.Format(CultureInfo.CurrentCulture, App.GetValueFromItemList("Home_StatusCount"), count);

            AttentionReadyCard.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
            AttentionReadyCard.Header = App.GetValueFromItemList("Home_ReadyTitle");
            // The quick check skips the clock and app updates, so say so instead of implying a full check.
            AttentionReadyCard.Description = App.GetValueFromItemList(
                snapshot.IncludesOnlineChecks ? "Home_ReadyFullDescription" : "Home_ReadyQuickDescription");
            (App.m_window as MainWindow)?.UpdateNeedsAttentionBadge(count);
        }

        private async void AttentionActionButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: NeedsAttentionItem item } button)
            {
                return;
            }

            button.IsEnabled = false;
            try
            {
                NeedsAttentionActionResult result = await NeedsAttentionActions.RunAsync(item, _lifetimeCancellation.Token);
                if (result.Message is null)
                {
                    return;
                }

                ActionInfoBar.Message = result.Message;
                ActionInfoBar.Severity = result.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error;
                ActionInfoBar.IsOpen = true;
                if (result.Succeeded)
                {
                    await LoadAttentionAsync(service =>
                        service.GetDashboardSnapshotAsync(forceRefresh: true, _lifetimeCancellation.Token));
                }
            }
            catch (OperationCanceledException) { /* the page closed before the action finished */ }
            catch (Exception exception)
            {
                App.logger.Warn(exception, "[NeedsAttention] Home action {Action} failed.", item.Action);
                ActionInfoBar.Message = App.GetValueFromItemList("NeedsAttention_ActionFailed");
                ActionInfoBar.Severity = InfoBarSeverity.Error;
                ActionInfoBar.IsOpen = true;
            }
            finally
            {
                button.IsEnabled = true;
            }
        }

        private void NeedsAttentionButton_Click(object sender, RoutedEventArgs e) =>
            (App.m_window as MainWindow)?.NavigateToPage(
                typeof(NeedsAttentionPage),
                "SynToolkit.Views.NeedsAttentionPage");

        private void ViewTweakHistoryButton_Click(object sender, RoutedEventArgs e) =>
            (App.m_window as MainWindow)?.NavigateToPage(typeof(ConfigPage), "Troubleshooting");

        private async Task LoadReleaseNotesAsync(CancellationToken cancellationToken)
        {
            try
            {
                GitHubRelease release = await new GitHubReleaseService().GetLatestReleaseAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                if (release is null)
                {
                    ReleaseExpander.Description = App.GetValueFromItemList("Home_ReleaseNotesError");
                    return;
                }

                ReleaseExpander.Header = release.Name;
                ReleaseExpander.Description = release.FormattedDate;
                ReleaseBody.Text = release.ShortBody;
                ReleaseExpander.IsEnabled = true;
            }
            catch (OperationCanceledException) { /* release notes refresh cancelled when the page closed */ }
            catch (Exception ex)
            {
                App.logger.Warn(ex, "Failed to load release notes on home page.");
                ReleaseExpander.Description = App.GetValueFromItemList("Home_ReleaseNotesError");
            }
        }

        // Always open the fixed releases list, never a tag-pinned html_url.
        private async void ViewAllReleasesButton_Click(object sender, RoutedEventArgs e) =>
            await CommunityLinks.LaunchUriAsync(GitHubReleaseService.ReleasesUrl);

        private void LoadFavorites()
        {
            FavoriteIdMigrationRegistry.MigrateFavoritesRegistry();

            _configurationItems = new List<IConfigurationItem>();
            // Get all values in the Favorites reg key
            string keyPath = @"SOFTWARE\SynToolkit\Favorites";
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(keyPath))
            {
                if (key != null)
                {
                    foreach (string valueName in key.GetValueNames())
                    {
                        try
                        {
                            foreach (string mappedId in FavoriteIdMigration.Expand(valueName))
                            {
                                var favorite = App.RootList.FirstOrDefault(item => item.Key == mappedId);
                                if (favorite is not null
                                    && !_configurationItems.Any(item => item.Key == favorite.Key))
                                {
                                    _configurationItems.Add(favorite);
                                }
                            }
                        }
                        catch
                        {
                            App.logger.Error(@$"Value {valueName} was not found in RootList when trying to initialize favorites");
                        }
                    }
                }
                else
                {
                    App.logger.Warn(@$"Key ""HKLM\SOFTWARE\SynToolkit\Favorites"" was not found");
                }
            }
            NoFavoritesText.Visibility = _configurationItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            FavoritesControl.ItemsSource = _configurationItems;
        }
        private void LoadText()
        {
            HomeHeaderText.Text = App.GetValueFromItemList("Home_HeaderText");
            try
            {
                WelcomeText.Text = string.Format(
                    CultureInfo.CurrentCulture,
                    App.WelcomeGreetingFormat,
                    App.DisplayUserName);
            }
            catch (FormatException)
            {
                WelcomeText.Text = App.IsReturningUser
                    ? $"Welcome back, {App.DisplayUserName}"
                    : $"Welcome, {App.DisplayUserName}";
            }
        }

        /// <summary>
        /// Deletes the profile
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private async void DeleteProfile(object sender, RoutedEventArgs e)
        {
            if (ProfilesListView.SelectedItem != null)
            {
                var selectedItem = ProfilesListView.SelectedItem as Profiles;

                if (selectedItem.Key != "default.json")
                {
                    ContentDialog dialog = new ContentDialog();

                    dialog.XamlRoot = this.XamlRoot;
                    dialog.Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style;
                    dialog.Title = App.GetValueFromItemList("DeleteProfileConfirmation");
                    dialog.PrimaryButtonText = App.GetValueFromItemList("Yes");
                    dialog.CloseButtonText = App.GetValueFromItemList("Cancel");
                    dialog.DefaultButton = ContentDialogButton.Primary;
                    dialog.PrimaryButtonCommand = _viewModel.RemoveProfileCommand;

                    var result = await dialog.ShowAsync();
                }
                else
                {
                    ContentDialog dialog = new ContentDialog();

                    dialog.XamlRoot = this.XamlRoot;
                    dialog.Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style;
                    dialog.Title = App.GetValueFromItemList("TryDeleteDefaultProfile");
                    dialog.CloseButtonText = App.GetValueFromItemList("Ok");
                    dialog.DefaultButton = ContentDialogButton.Primary;

                    var result = await dialog.ShowAsync();
                }
            }
        }


        private async void SetProfile_Click(object sender, RoutedEventArgs e)
        {
            ContentDialog dialog = new ContentDialog();

            dialog.XamlRoot = this.XamlRoot;
            dialog.Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style;
            dialog.Title = App.GetValueFromItemList("Home_SetProfileConfig");
            dialog.PrimaryButtonText = App.GetValueFromItemList("Yes"); ;
            dialog.CloseButtonText = App.GetValueFromItemList("No"); ;
            dialog.DefaultButton = ContentDialogButton.Primary;

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                _ = RestartPCPrompt();
                _viewModel.SetProfileCommand.Execute(this);
            }
        }

        /// <summary>
        /// Prompts the user to restart their PC
        /// </summary>
        private async Task RestartPCPrompt()
        {
            ContentDialog dialog = new ContentDialog();

            dialog.XamlRoot = this.XamlRoot;
            dialog.Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style;
            dialog.Title = App.GetValueFromItemList("RestartPCPromptHeader");
            dialog.PrimaryButtonText = App.GetValueFromItemList("Restart"); ;
            dialog.CloseButtonText = App.GetValueFromItemList("Later"); ;
            dialog.DefaultButton = ContentDialogButton.Primary;
            dialog.PrimaryButtonCommand = new RelayCommand(ComputerStateHelper.RestartComputer);

            try
            {
                var result = await dialog.ShowAsync();
                if (result == ContentDialogResult.Primary)
                {
                    ComputerStateHelper.RestartComputer();
                }
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "[Home] The restart prompt could not be shown.");
            }
        }

        private async Task NewProfile()
        {
            ContentDialog dialog = new ContentDialog();

            dialog.XamlRoot = this.XamlRoot;
            dialog.Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style;
            dialog.Title = App.GetValueFromItemList("NewProfilesButton");
            dialog.PrimaryButtonText = App.GetValueFromItemList("Create");
            dialog.CloseButtonText = App.GetValueFromItemList("Cancel");
            dialog.Content = new NewProfilePage(_viewModel);
            dialog.DefaultButton = ContentDialogButton.Primary;

            try
            {
                var result = await dialog.ShowAsync();

                if (result == ContentDialogResult.Primary)
                {
                    _viewModel.AddProfileCommand.Execute(null);
                }
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "[Home] The new profile dialog could not be shown.");
            }
            Name = "";
        }

        private void Button_Click(object sender, RoutedEventArgs e)
        {
            _ = NewProfile();
        }

        private void SetProfile_Loaded(object sender, RoutedEventArgs e)
        {
            var button = sender as MenuFlyoutItem;
            button.Text = App.GetValueFromItemList("Home_SetProfileBtn");
        }

        private void DeleteProfile_Loaded(object sender, RoutedEventArgs e)
        {
            var button = sender as MenuFlyoutItem;
            button.Text = App.GetValueFromItemList("Home_DeleteProfileBtn");
        }
        private void ToggleSwitch_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is ToggleSwitch toggleSwitch)
            {
                toggleSwitch.Toggled -= ToggleSwitchBehavior.OnToggled;
                toggleSwitch.Toggled += ToggleSwitchBehavior.OnToggled;
            }
        }

        private async void LinkCard_Click(object sender, RoutedEventArgs e)
        {
            SettingsCard linkCard = sender as SettingsCard;
            LinksViewModel linkVM = linkCard.DataContext as LinksViewModel;
            await Windows.System.Launcher.LaunchUriAsync(new Uri(linkVM.Link));
        }

        private void MenuFlyoutItem_Click(object sender, RoutedEventArgs e)
        {
            MenuFlyoutItem menuFlyoutItem = sender as MenuFlyoutItem;
            try
            {
                RegistryHelper.DeleteValue(@"HKLM\SOFTWARE\\SynToolkit\\Favorites", menuFlyoutItem.Tag.ToString());
                LoadFavorites();
            }
            catch
            {
                App.logger.Error($@"{menuFlyoutItem.Tag.ToString()} value was not found");
            }
        }
    }
}
