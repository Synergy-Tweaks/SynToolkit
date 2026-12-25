#nullable enable

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;

namespace SynToolkit.Controls
{
    /// <param name="Notes">Plain-text release notes; the section is hidden when empty.</param>
    public sealed record UpdateOffer(
        string Title,
        string Body,
        string Details,
        string? Notes,
        string PrimaryLabel);

    /// <summary>
    /// One available update inside <see cref="Views.UpdateDialog"/>.
    /// </summary>
    public sealed partial class UpdateOfferCard : UserControl
    {
        private const double MinimumNotesHeight = 60;

        public UpdateOfferCard()
        {
            InitializeComponent();
            NotesHeader.Text = App.GetValueFromItemList("UpdateDialog_WhatsNew");
            NotesLink.Content = App.GetValueFromItemList("UpdateDialog_ReadOnGitHub");
            LaterButton.Content = App.GetValueFromItemList("SynToolkitUpdate_RemindLater");
            SkipButton.Content = App.GetValueFromItemList("SynToolkitUpdate_SkipVersion");
        }

        public event EventHandler? PrimaryRequested;
        public event EventHandler? NotesRequested;
        public event EventHandler? LaterRequested;
        public event EventHandler? SkipRequested;

        public void Show(UpdateOffer offer)
        {
            TitleText.Text = offer.Title;
            BodyText.Text = offer.Body;
            DetailsText.Text = offer.Details;
            DetailsText.Visibility = string.IsNullOrWhiteSpace(offer.Details) ? Visibility.Collapsed : Visibility.Visible;
            NotesText.Text = offer.Notes ?? string.Empty;
            NotesPanel.Visibility = string.IsNullOrWhiteSpace(offer.Notes) ? Visibility.Collapsed : Visibility.Visible;
            PrimaryButton.Content = offer.PrimaryLabel;
            Visibility = Visibility.Visible;
        }

        /// <summary>Limits the notes box; too little room leaves only the link to the full notes.</summary>
        public void SetNotesHeight(double height)
        {
            Visibility box = height < MinimumNotesHeight ? Visibility.Collapsed : Visibility.Visible;
            NotesHeader.Visibility = box;
            NotesBox.Visibility = box;
            NotesScroller.MaxHeight = Math.Max(height, MinimumNotesHeight);
        }

        public void FocusPrimary() => PrimaryButton.Focus(FocusState.Programmatic);

        private void PrimaryButton_Click(object sender, RoutedEventArgs e) => PrimaryRequested?.Invoke(this, EventArgs.Empty);

        private void NotesLink_Click(object sender, RoutedEventArgs e) => NotesRequested?.Invoke(this, EventArgs.Empty);

        private void LaterButton_Click(object sender, RoutedEventArgs e) => LaterRequested?.Invoke(this, EventArgs.Empty);

        private void SkipButton_Click(object sender, RoutedEventArgs e) => SkipRequested?.Invoke(this, EventArgs.Empty);
    }
}
