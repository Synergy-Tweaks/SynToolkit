#nullable enable

using SynToolkit.Services.Win32Priority;
using SynToolkit.Stores;
using SynToolkit.Utils;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SynToolkit.Services.ConfigurationServices
{
    /// <summary>
    /// Foreground App Boost dropdown for Win32PrioritySeparation (ControlSet001).
    /// </summary>
    internal sealed class ForegroundAppBoostConfigurationService :
        IMultiOptionConfigurationServices,
        IPromptingMultiOptionConfigurationService
    {
        private const string KeyPath = @"HKLM\SYSTEM\CurrentControlSet\Control\PriorityControl";
        private const string ValueName = "Win32PrioritySeparation";

        private readonly MultiOptionConfigurationStore _store;

        public ForegroundAppBoostConfigurationService(
            [FromKeyedServices("ProgramPriority")] MultiOptionConfigurationStore store)
        {
            Win32PrioritySeparationValues.EnsurePresetValuesUnique();

            _store = store;
            _store.Options = new List<string>(Win32PrioritySeparationValues.DropdownLabels);
        }

        public bool IsCustomPromptOption(int statusIndex) =>
            statusIndex == Win32PrioritySeparationValues.CustomOptionIndex;

        public int? ResolveValue(string option) => Win32PrioritySeparationValues.TryResolveLabel(option);

        public void ChangeStatus(int status)
        {
            if (IsCustomPromptOption(status))
            {
                throw new InvalidOperationException(
                    "Custom Value must be applied through the custom-value dialog.");
            }

            if (status < 0 || status >= Win32PrioritySeparationValues.Presets.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(status));
            }

            int target = Win32PrioritySeparationValues.Presets[status].Value;
            ApplyRawValue(target);
        }

        public string Status()
        {
            Win32PrioritySeparationValues.DetectionResult detection = DetectFromRegistry();
            SyncStore(detection);
            return detection.PresetLabel;
        }

        public string GetStatusWarning() => DetectFromRegistry().Warning ?? string.Empty;

        public Win32PrioritySeparationValues.DetectionResult DetectFromRegistry()
        {
            object? raw = null;
            try
            {
                raw = RegistryHelper.GetValue(KeyPath, ValueName);
            }
            catch (Exception exception)
            {
                App.logger.Warn(exception, "[ForegroundAppBoost] Unable to read Win32PrioritySeparation.");
            }

            return Win32PrioritySeparationValues.DetectCurrentState(raw);
        }

        public void ApplyRawValue(int value)
        {
            Win32PrioritySeparationValues.DetectionResult before = DetectFromRegistry();
            if (before.RawValue == value
                && before.Kind is not Win32PrioritySeparationValues.DetectionKind.Unsupported)
            {
                // Already matches; still sync UI labels.
                SyncStore(before);
                return;
            }

            RegistryHelper.SetValue(KeyPath, ValueName, value, RegistryValueKind.DWord);

            object? readBack = RegistryHelper.GetValue(KeyPath, ValueName);
            Win32PrioritySeparationValues.DetectionResult after =
                Win32PrioritySeparationValues.DetectCurrentState(readBack);

            if (after.RawValue != value)
            {
                throw new InvalidOperationException(
                    "Win32PrioritySeparation write could not be verified. The registry value did not match what was written.");
            }

            SyncStore(after);
            App.ReportConfigurationActionSuccess(
                "Foreground App Boost updated. New processes pick this up immediately; a sign-out can help stubborn apps.");
        }

        public async Task<int?> PromptCustomValueAsync()
        {
            Win32PrioritySeparationValues.DetectionResult detection = DetectFromRegistry();
            int prefill = Win32PrioritySeparationValues.PrefillCustomDialogValue(detection);

            DispatcherQueue? queue = App.m_window?.DispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
            if (queue is null || queue.HasThreadAccess)
            {
                return await ShowCustomValueDialogAsync(prefill);
            }

            TaskCompletionSource<int?> completion = new();
            if (!queue.TryEnqueue(async () =>
                {
                    try
                    {
                        completion.TrySetResult(await ShowCustomValueDialogAsync(prefill));
                    }
                    catch (Exception exception)
                    {
                        completion.TrySetException(exception);
                    }
                }))
            {
                throw new InvalidOperationException("Unable to open the custom value dialog on the UI thread.");
            }

            return await completion.Task;
        }

        private void SyncStore(Win32PrioritySeparationValues.DetectionResult detection)
        {
            // A new list instead of an edit: this can run off the UI thread while the dropdown reads it.
            // An unchanged list is kept, because replacing it resets the dropdown.
            List<string> options = Win32PrioritySeparationValues.BuildOptions(detection);
            if (!options.SequenceEqual(_store.Options))
            {
                _store.Options = options;
            }

            _store.CurrentSetting = detection.PresetLabel;
        }

        private static async Task<int?> ShowCustomValueDialogAsync(int prefill)
        {
            TextBox input = new()
            {
                Text = prefill.ToString(System.Globalization.CultureInfo.InvariantCulture),
                PlaceholderText = "Try 36",
            };

            TextBlock validation = new()
            {
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 80, 80)),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 8, 0, 0),
            };

            TextBlock helper = new()
            {
                Text = "Updates the Win32PrioritySeparation DWORD directly. Switch back to Default if responsiveness gets worse.",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.8,
                Margin = new Thickness(0, 0, 0, 8),
            };

            TextBlock context = new()
            {
                Text = Win32PrioritySeparationValues.BuildCustomAllowedValuesHelperText(),
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.8,
                Margin = new Thickness(0, 0, 0, 12),
            };

            TextBlock hexHint = new()
            {
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.8,
                Margin = new Thickness(0, 8, 0, 0),
            };

            void RefreshValidation()
            {
                bool valid = Win32PrioritySeparationValues.TryValidateCustomInput(
                    input.Text,
                    out _,
                    out string? error);
                validation.Text = error ?? string.Empty;
                validation.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
                hexHint.Text = Win32PrioritySeparationValues.BuildHexHint(input.Text);
                hexHint.Visibility = valid ? Visibility.Visible : Visibility.Collapsed;
            }

            input.TextChanged += (_, _) => RefreshValidation();
            RefreshValidation();

            StackPanel panel = new() { Spacing = 4 };
            panel.Children.Add(helper);
            panel.Children.Add(context);
            panel.Children.Add(input);
            panel.Children.Add(validation);
            panel.Children.Add(hexHint);

            ContentDialog dialog = new()
            {
                Title = "Custom Foreground App Boost",
                Content = panel,
                PrimaryButtonText = "Apply",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = App.XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
            };

            dialog.PrimaryButtonClick += (sender, args) =>
            {
                if (!Win32PrioritySeparationValues.TryValidateCustomInput(
                        input.Text,
                        out _,
                        out string? error))
                {
                    args.Cancel = true;
                    validation.Text = error ?? "Invalid value.";
                    validation.Visibility = Visibility.Visible;
                }
            };

            ContentDialogResult result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary)
            {
                return null;
            }

            if (!Win32PrioritySeparationValues.TryValidateCustomInput(input.Text, out int value, out _))
            {
                return null;
            }

            return value;
        }
    }
}
