#nullable enable

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SynToolkit.Controls;
using SynToolkit.Services;
using SynToolkit.Services.SynergyOsUpdate;
using SynToolkit.Services.SynToolkitUpdate;
using SynToolkit.Utils;
using System;
using System.Globalization;
using System.Threading;

namespace SynToolkit.Views
{
    /// <summary>
    /// Announces new SynToolkit and SynergyOS releases. SynToolkit can be updated from here;
    /// SynergyOS is updated through its playbook, so that card only opens the release page.
    /// </summary>
    public sealed partial class UpdateDialog : ContentDialog
    {
        private const double MaximumNotesHeight = 190;

        // Height the dialog needs besides the notes, so the buttons stay visible without scrolling.
        private const double SingleOfferHeight = 370;
        private const double BothOffersHeight = 540;

        private readonly SynToolkitCachedRelease? _toolkitRelease;
        private readonly SynergyOsCachedRelease? _synergyOsRelease;
        private readonly bool _canInstall;
        private CancellationTokenSource? _installCancellation;
        private bool _isInstalling;

        public UpdateDialog(
            SynToolkitCachedRelease? toolkitRelease,
            UpdateOffer? toolkitOffer,
            bool canInstall,
            SynergyOsCachedRelease? synergyOsRelease,
            UpdateOffer? synergyOsOffer)
        {
            InitializeComponent();
            _toolkitRelease = toolkitRelease;
            _synergyOsRelease = synergyOsRelease;
            _canInstall = canInstall;

            CloseNoteText.Text = Text("UpdateDialog_CloseNote");
            CancelButton.Content = Text("Cancel");
            FailedTitle.Text = Text("UpdateDialog_FailedTitle");
            FailedBody.Text = Text("UpdateDialog_FailedBody");
            TryAgainButton.Content = Text("UpdateDialog_TryAgain");
            FailedReleaseButton.Content = Text("SynToolkitUpdate_ViewRelease");
            FailedLaterButton.Content = Text("SynToolkitUpdate_RemindLater");

            bool both = toolkitOffer is not null && synergyOsOffer is not null;
            if (toolkitOffer is not null)
            {
                ToolkitCard.Show(toolkitOffer);
            }

            if (synergyOsOffer is not null)
            {
                SynergyOsCard.Show(synergyOsOffer);
            }

            OffersDivider.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        }

        private static string Text(string key) => App.GetValueFromItemList(key);

        private static string Format(string key, params object[] values) =>
            string.Format(CultureInfo.CurrentCulture, Text(key), values);

        private void Dialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args)
        {
            if (_toolkitRelease is not null)
            {
                SynToolkitUpdateChecker.Default.MarkNotifiedThisSession();
            }

            if (_synergyOsRelease is not null)
            {
                SynergyOsUpdateChecker.Default.MarkNotifiedThisSession();
            }

            XamlRoot.Changed += XamlRoot_Changed;
            FitNotes();
            (ToolkitCard.Visibility == Visibility.Visible ? ToolkitCard : SynergyOsCard).FocusPrimary();
        }

        private void Dialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args) =>
            XamlRoot.Changed -= XamlRoot_Changed;

        private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args) => FitNotes();

        private void FitNotes()
        {
            bool both = OffersDivider.Visibility == Visibility.Visible;
            double height = XamlRoot.Size.Height;
            double notesHeight = Math.Min(
                MaximumNotesHeight,
                both ? (height - BothOffersHeight) / 2 : height - SingleOfferHeight);
            ToolkitCard.SetNotesHeight(notesHeight);
            SynergyOsCard.SetNotesHeight(notesHeight);
        }

        // Esc must not hide a running download; Cancel is the way out.
        private void Dialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args) =>
            args.Cancel = _isInstalling;

        private async void ToolkitCard_NotesRequested(object? sender, object e) =>
            await CommunityLinks.LaunchUriAsync(SynToolkitReleaseUrl.ResolveSafeOpenUrl());

        private async void SynergyOsCard_NotesRequested(object? sender, object e) =>
            await CommunityLinks.LaunchUriAsync(SynergyOsReleaseUrl.ResolveSafeOpenUrl());

        private async void ToolkitCard_PrimaryRequested(object? sender, object e)
        {
            if (!_canInstall)
            {
                await CommunityLinks.LaunchUriAsync(SynToolkitReleaseUrl.ResolveSafeOpenUrl());
                Dismiss(ToolkitCard);
                return;
            }

            if (_isInstalling)
            {
                return;
            }

            _isInstalling = true;
            using CancellationTokenSource cancellation = new();
            _installCancellation = cancellation;
            ShowProgress(new UpdateInstallProgress(UpdateInstallStage.Downloading));
            ShowPanel(ProgressPanel);
            CancelButton.Focus(FocusState.Programmatic);

            // Progress<T> can deliver a report after the task finished; the flag drops those.
            UpdateInstallOutcome outcome = await SynToolkitUpdateHelper.InstallUpdateAsync(
                new Progress<UpdateInstallProgress>(progress =>
                {
                    if (_isInstalling)
                    {
                        ShowProgress(progress);
                    }
                }),
                cancellation.Token);

            _installCancellation = null;
            _isInstalling = false;
            switch (outcome)
            {
                case UpdateInstallOutcome.Started:
                    Hide();
                    break;
                case UpdateInstallOutcome.Canceled:
                    ShowPanel(OffersPanel);
                    ToolkitCard.FocusPrimary();
                    break;
                default:
                    ShowPanel(FailedPanel);
                    TryAgainButton.Focus(FocusState.Programmatic);
                    break;
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e) => _installCancellation?.Cancel();

        private void ToolkitCard_LaterRequested(object? sender, object e)
        {
            if (_toolkitRelease is not null)
            {
                SynToolkitUpdateChecker.Default.RemindLater(_toolkitRelease);
            }

            Dismiss(ToolkitCard);
        }

        private void ToolkitCard_SkipRequested(object? sender, object e)
        {
            if (_toolkitRelease is not null)
            {
                SynToolkitUpdateChecker.Default.SkipVersion(_toolkitRelease);
            }

            Dismiss(ToolkitCard);
        }

        private async void SynergyOsCard_PrimaryRequested(object? sender, object e)
        {
            await CommunityLinks.LaunchUriAsync(SynergyOsReleaseUrl.ResolveSafeOpenUrl());
            Dismiss(SynergyOsCard);
        }

        private void SynergyOsCard_LaterRequested(object? sender, object e)
        {
            if (_synergyOsRelease is not null)
            {
                SynergyOsUpdateChecker.Default.RemindLater(_synergyOsRelease);
            }

            Dismiss(SynergyOsCard);
        }

        private void SynergyOsCard_SkipRequested(object? sender, object e)
        {
            if (_synergyOsRelease is not null)
            {
                SynergyOsUpdateChecker.Default.SkipVersion(_synergyOsRelease);
            }

            Dismiss(SynergyOsCard);
        }

        /// <summary>Removes one card and closes the dialog when no card is left.</summary>
        private void Dismiss(UpdateOfferCard card)
        {
            card.Visibility = Visibility.Collapsed;
            OffersDivider.Visibility = Visibility.Collapsed;

            UpdateOfferCard other = ReferenceEquals(card, ToolkitCard) ? SynergyOsCard : ToolkitCard;
            if (other.Visibility != Visibility.Visible)
            {
                Hide();
                return;
            }

            FitNotes();
            ShowPanel(OffersPanel);
            other.FocusPrimary();
        }

        private void ShowPanel(UIElement panel)
        {
            foreach (UIElement candidate in new UIElement[] { OffersPanel, ProgressPanel, FailedPanel })
            {
                candidate.Visibility = ReferenceEquals(candidate, panel) ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void ShowProgress(UpdateInstallProgress progress)
        {
            string title = progress.Stage switch
            {
                UpdateInstallStage.Verifying => Text("UpdateDialog_Verifying"),
                UpdateInstallStage.Starting => Text("UpdateDialog_Starting"),
                _ => Format("UpdateDialog_Downloading", _toolkitRelease?.Version ?? string.Empty)
            };
            if (ProgressTitle.Text != title)
            {
                ProgressTitle.Text = title;
            }

            bool hasTotal = progress.TotalBytes is > 0;
            DownloadBar.IsIndeterminate = !hasTotal;
            DownloadBar.Value = hasTotal ? (double)progress.BytesReceived / progress.TotalBytes!.Value : 0;
            ProgressText.Text = hasTotal
                ? Format("UpdateDialog_DownloadProgress", Megabytes(progress.BytesReceived), Megabytes(progress.TotalBytes!.Value))
                : string.Empty;

            // Once the installer is running there is nothing left to cancel.
            CancelButton.Visibility = progress.Stage == UpdateInstallStage.Starting
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        internal static string Megabytes(long bytes) =>
            (bytes / (1024d * 1024d)).ToString("N0", CultureInfo.CurrentCulture);
    }
}
