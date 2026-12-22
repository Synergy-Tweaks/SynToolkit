#nullable enable

using System;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SynToolkit.ViewModels;

namespace SynToolkit.Views
{
    public sealed partial class TweakHistoryPanel : UserControl
    {
        private readonly TweakHistoryViewModel _viewModel;

        public TweakHistoryPanel()
        {
            InitializeComponent();
            _viewModel = App._host.Services.GetRequiredService<TweakHistoryViewModel>();
            DataContext = _viewModel;
        }

        /// <summary>Hides the heading and limits the list, for pages that supply their own heading.</summary>
        public bool IsCompact
        {
            get => _viewModel.IsCompact;
            set
            {
                _viewModel.IsCompact = value;
                TitleText.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
                DescriptionText.Visibility = TitleText.Visibility;
            }
        }

        public void Activate()
        {
            _ = RunAsync(_viewModel.LoadAsync);
        }

        private void Undo_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: TweakHistoryRow row })
            {
                _ = RunAsync(() => ConfirmAndApplyAsync(
                    row, "TweakHistory_UndoConfirmTitle", "TweakHistory_UndoConfirm", "TweakHistory_UndoButton", _viewModel.UndoAsync));
            }
        }

        private void RestoreOriginal_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: TweakHistoryRow row })
            {
                _ = RunAsync(() => ConfirmAndApplyAsync(
                    row, "TweakHistory_OriginalConfirmTitle", "TweakHistory_OriginalConfirm", "TweakHistory_OriginalButton", _viewModel.RestoreOriginalAsync));
            }
        }

        private async Task ConfirmAndApplyAsync(
            TweakHistoryRow row,
            string titleKey,
            string messageKey,
            string buttonKey,
            Func<TweakHistoryRow, Task> apply)
        {
            ContentDialog dialog = new()
            {
                Title = App.GetValueFromItemList(titleKey),
                Content = new TextBlock
                {
                    Text = string.Format(CultureInfo.CurrentCulture, App.GetValueFromItemList(messageKey), row.Title)
                        + Environment.NewLine + Environment.NewLine
                        + App.GetValueFromItemList("TweakHistory_ConfirmNote"),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = App.GetValueFromItemList(buttonKey),
                CloseButtonText = App.GetValueFromItemList("Cancel"),
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await apply(row);
            }
        }

        // Nothing awaits these handlers, so failures must be logged here. IsBusy also blocks a second dialog.
        private async Task RunAsync(Func<Task> action)
        {
            if (_viewModel.IsBusy)
            {
                return;
            }

            _viewModel.IsBusy = true;
            try
            {
                await action();
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "[TWEAKJOURNAL] The tweak history could not be updated.");
            }
            finally
            {
                _viewModel.IsBusy = false;
            }
        }
    }
}
