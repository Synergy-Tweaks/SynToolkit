#nullable enable

using System;
using System.Threading.Tasks;
using SynToolkit.Services.ConfigurationServices;
using SynToolkit.Services.TweakJournal;
using SynToolkit.Stores;
using SynToolkit.ViewModels;

namespace SynToolkit.Commands
{
    public class MultiOptionSaveConfigurationCommand : AsyncCommandBase
    {
        private readonly MultiOptionConfigurationItemViewModel _configurationItemViewModel;
        private readonly MultiOptionConfigurationStore _configurationStore;
        private readonly IMultiOptionConfigurationServices _configurationService;

        public MultiOptionSaveConfigurationCommand(
            MultiOptionConfigurationItemViewModel configurationItemViewModel,
            MultiOptionConfigurationStore configurationStore,
            IMultiOptionConfigurationServices configurationService)
        {
            _configurationItemViewModel = configurationItemViewModel;
            _configurationStore = configurationStore;
            _configurationService = configurationService;
        }

        /// <summary>History label: the preset that has this value, or a custom value.</summary>
        private string DescribeValue(IPromptingMultiOptionConfigurationService service, int value)
        {
            // The presets come before the entry that opens the dialog.
            for (int index = 0; index < _configurationItemViewModel.Options.Count; index++)
            {
                if (service.IsCustomPromptOption(index))
                {
                    break;
                }

                if (service.ResolveValue(_configurationItemViewModel.Options[index]) == value)
                {
                    return $"Option{index}";
                }
            }

            return "Custom";
        }

        /// <summary>
        /// Saves the state of a MultiOptionConfigurationService
        /// </summary>
        protected override async Task ExecuteAsync(object? parameter)
        {
            string selected = _configurationStore.CurrentSetting;
            int currentSetting = _configurationItemViewModel.Options.IndexOf(selected);

            App.logger.Info($"Changed {_configurationItemViewModel.Key} to option index {currentSetting}");
            _configurationItemViewModel.IsBusy = true;

            try
            {
                if (_configurationService is IPromptingMultiOptionConfigurationService prompting
                    && prompting.IsCustomPromptOption(currentSetting))
                {
                    int? customValue = await prompting.PromptCustomValueAsync();
                    if (customValue is null)
                    {
                        _configurationItemViewModel.ErrorMessage = string.Empty;
                        await _configurationItemViewModel.RefreshCurrentSettingAsync();
                        _configurationItemViewModel.ApplyStatusWarning(prompting.GetStatusWarning());
                        return;
                    }

                    await Task.Run(() => TweakJournalRuntime.Run(
                        _configurationItemViewModel.Key,
                        "Custom",
                        () => prompting.ApplyRawValue(customValue.Value)));
                }
                else if (_configurationService is IPromptingMultiOptionConfigurationService valued
                    && valued.ResolveValue(selected) is int value)
                {
                    // Profiles select by name, and a saved custom value is not always in the list.
                    await Task.Run(() => TweakJournalRuntime.Run(
                        _configurationItemViewModel.Key,
                        DescribeValue(valued, value),
                        () => valued.ApplyRawValue(value)));
                }
                else
                {
                    await Task.Run(() => TweakJournalRuntime.Run(
                        _configurationItemViewModel.Key,
                        $"Option{currentSetting}",
                        () => _configurationService.ChangeStatus(currentSetting)));
                }

                _configurationItemViewModel.ErrorMessage = string.Empty;
                await _configurationItemViewModel.RefreshCurrentSettingAsync();
                if (_configurationService is IWarnedMultiOptionConfigurationService warnedAfter)
                {
                    _configurationItemViewModel.ApplyStatusWarning(warnedAfter.GetStatusWarning());
                }
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, $"Unable to apply {_configurationItemViewModel.Key} option {currentSetting}.");
                _configurationItemViewModel.ErrorMessage = exception.Message;
                await _configurationItemViewModel.RefreshCurrentSettingAsync();
                if (_configurationService is IWarnedMultiOptionConfigurationService warnedError)
                {
                    _configurationItemViewModel.ApplyStatusWarning(warnedError.GetStatusWarning());
                }
            }
            finally
            {
                _configurationItemViewModel.IsBusy = false;
            }
        }
    }
}
