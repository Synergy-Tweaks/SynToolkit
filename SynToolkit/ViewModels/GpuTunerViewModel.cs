#nullable enable

using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using SynToolkit.Models.GpuTuning;
using SynToolkit.Services;
using SynToolkit.Services.GpuTuning;

namespace SynToolkit.ViewModels;

public partial class GpuTunerViewModel : ObservableObject
{
    private readonly GpuTuningSession _session;
    private readonly DispatcherQueue _dispatcherQueue;
    private CancellationTokenSource? _pollCancellation;
    private DispatcherQueueTimer? _countdownTimer;
    private int _countdownSeconds;

    public GpuTunerViewModel(GpuTuningSession session)
    {
        _session = session;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        IsLaptop = session.IsLaptop;
    }

    public ObservableCollection<GpuTuningDevice> Devices { get; } = [];

    public bool IsLaptop { get; }

    [ObservableProperty] public partial GpuTuningDevice? SelectedDevice { get; set; }
    [ObservableProperty] public partial string SelectedGpuName { get; set; } = L("GpuTuner_DetectingGpu");
    [ObservableProperty] public partial string SelectedGpuIconPath { get; set; } = GpuVendorClassification.DefaultGpuIconPath;
    [ObservableProperty] public partial string SupportBadgeText { get; set; } = string.Empty;
    [ObservableProperty] public partial string CoreStat { get; set; } = "—";
    [ObservableProperty] public partial string MemoryStat { get; set; } = "—";
    [ObservableProperty] public partial string TempStat { get; set; } = "—";
    [ObservableProperty] public partial string PowerStat { get; set; } = "—";
    [ObservableProperty] public partial string FanStat { get; set; } = "—";
    [ObservableProperty] public partial bool ShowDeviceSelector { get; set; }
    [ObservableProperty] public partial bool IsMonitoringOnly { get; set; }
    [ObservableProperty] public partial string ApiInfoMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasApiInfo { get; set; }
    [ObservableProperty] public partial string StatusMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasStatus { get; set; }
    [ObservableProperty] public partial bool StatusIsError { get; set; }

    [ObservableProperty] public partial bool CoreEnabled { get; set; }
    [ObservableProperty] public partial double CoreMin { get; set; }
    [ObservableProperty] public partial double CoreMax { get; set; } = 1;
    [ObservableProperty] public partial double CoreStep { get; set; } = 1;
    [ObservableProperty] public partial double CoreValue { get; set; }
    [ObservableProperty] public partial string CoreLockReason { get; set; } = string.Empty;
    [ObservableProperty] public partial string CoreValueText { get; set; } = "—";

    [ObservableProperty] public partial bool MemoryEnabled { get; set; }
    [ObservableProperty] public partial double MemoryMin { get; set; }
    [ObservableProperty] public partial double MemoryMax { get; set; } = 1;
    [ObservableProperty] public partial double MemoryStep { get; set; } = 1;
    [ObservableProperty] public partial double MemoryValue { get; set; }
    [ObservableProperty] public partial string MemoryLockReason { get; set; } = string.Empty;
    [ObservableProperty] public partial string MemoryValueText { get; set; } = "—";

    [ObservableProperty] public partial bool PowerEnabled { get; set; }
    [ObservableProperty] public partial double PowerMin { get; set; }
    [ObservableProperty] public partial double PowerMax { get; set; } = 1;
    [ObservableProperty] public partial double PowerStep { get; set; } = 1;
    [ObservableProperty] public partial double PowerValue { get; set; }
    [ObservableProperty] public partial string PowerLockReason { get; set; } = string.Empty;
    [ObservableProperty] public partial string PowerValueText { get; set; } = "—";

    [ObservableProperty] public partial bool TempEnabled { get; set; }
    [ObservableProperty] public partial double TempMin { get; set; }
    [ObservableProperty] public partial double TempMax { get; set; } = 1;
    [ObservableProperty] public partial double TempStep { get; set; } = 1;
    [ObservableProperty] public partial double TempValue { get; set; }
    [ObservableProperty] public partial string TempLockReason { get; set; } = string.Empty;
    [ObservableProperty] public partial string TempValueText { get; set; } = "—";

    [ObservableProperty] public partial bool FanEnabled { get; set; }
    [ObservableProperty] public partial double FanMin { get; set; }
    [ObservableProperty] public partial double FanMax { get; set; } = 1;
    [ObservableProperty] public partial double FanStep { get; set; } = 1;
    [ObservableProperty] public partial double FanValue { get; set; }
    [ObservableProperty] public partial string FanLockReason { get; set; } = string.Empty;
    [ObservableProperty] public partial string FanValueText { get; set; } = "—";

    [ObservableProperty] public partial bool FanAutomaticEnabled { get; set; }
    [ObservableProperty] public partial bool FanManualEnabled { get; set; }
    [ObservableProperty] public partial bool FanCurveEnabled { get; set; }
    [ObservableProperty] public partial string FanCurveLockReason { get; set; } = string.Empty;
    [ObservableProperty] public partial int FanModeIndex { get; set; }
    [ObservableProperty] public partial bool CanApply { get; set; }
    [ObservableProperty] public partial bool CanWrite { get; set; }
    [ObservableProperty] public partial bool ShowCountdown { get; set; }
    [ObservableProperty] public partial string CountdownText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool ApplyProfileAtStartup { get; set; }
    [ObservableProperty] public partial GpuTunerPreset SelectedPreset { get; set; } = GpuTunerPreset.Custom;
    [ObservableProperty] public partial bool HasDiscreteAmdOrNvidia { get; set; }
    [ObservableProperty] public partial bool ShowUnsupportedWarning { get; set; }

    public bool ShowLaptopWarning => IsLaptop;
    public string OverheatWarningMessage => L("GpuTuner_WarningOverheat");
    public string LaptopWarningMessage => L("GpuTuner_WarningLaptop");
    public string UnsupportedWarningMessage => L("GpuTuner_WarningUnsupported");

    public async Task LoadAsync()
    {
        SelectedGpuName = L("GpuTuner_DetectingGpu");
        SelectedGpuIconPath = GpuVendorClassification.DefaultGpuIconPath;
        SupportBadgeText = string.Empty;
        var devices = await _session.DiscoverAsync().ConfigureAwait(true);
        Devices.Clear();
        foreach (GpuTuningDevice device in devices)
        {
            Devices.Add(device);
        }

        ShowDeviceSelector = Devices.Count > 1;
        HasDiscreteAmdOrNvidia = Devices.Any(device => device.IsDiscreteAmdOrNvidia);
        string? previousId = SelectedDevice?.Id;
        SelectedDevice = previousId is null
            ? null
            : Devices.FirstOrDefault(device => string.Equals(device.Id, previousId, StringComparison.OrdinalIgnoreCase));
        SelectedDevice ??= Devices.FirstOrDefault(device => device.CanWrite)
            ?? Devices.FirstOrDefault(device => device.IsDiscreteAmdOrNvidia)
            ?? Devices.FirstOrDefault();
        UpdateSelectedGpuCard();
        if (SelectedDevice is not null)
        {
            await RefreshSnapshotAsync(applySliderValues: true).ConfigureAwait(true);
        }
        else
        {
            IsMonitoringOnly = true;
            CanWrite = false;
            CanApply = false;
            ShowUnsupportedWarning = true;
            ApiInfoMessage = L("GpuTuner_NoGpu");
            HasApiInfo = true;
            UpdateSelectedGpuCard();
        }

        GpuTuningSavedProfile? profile = _session.ReadProfile();
        ApplyProfileAtStartup = profile?.ApplyAtStartup == true;
    }

    public void StartPolling()
    {
        StopPolling();
        _pollCancellation = new CancellationTokenSource();
        _ = PollLoopAsync(_pollCancellation.Token);
    }

    public void StopPolling()
    {
        _pollCancellation?.Cancel();
        _pollCancellation?.Dispose();
        _pollCancellation = null;
        // The safety countdown must also run while the page is hidden.
    }

    public async Task SelectDeviceAsync(GpuTuningDevice? device)
    {
        CanApply = CanWrite = false;
        SelectedDevice = device;
        UpdateSelectedGpuCard();
        await RefreshSnapshotAsync(applySliderValues: true).ConfigureAwait(true);
    }

    public void ApplyPreset(GpuTunerPreset preset)
    {
        SelectedPreset = preset;
        if (preset != GpuTunerPreset.Stock || SelectedDevice is null)
        {
            return;
        }

        GpuTuningSavedProfile? stock = _session.ReadStock(SelectedDevice.Id);
        if (stock is null)
        {
            return;
        }

        if (CoreEnabled && stock.CoreClock is double core) CoreValue = core;
        if (MemoryEnabled && stock.MemoryClock is double memory) MemoryValue = memory;
        if (PowerEnabled && stock.PowerLimit is double power) PowerValue = power;
        if (TempEnabled && stock.TemperatureTarget is double temp) TempValue = temp;
        if (FanEnabled && stock.FanSpeed is double fan) FanValue = fan;
        FanModeIndex = stock.FanMode switch
        {
            GpuFanMode.Manual => 1,
            GpuFanMode.CustomCurve => 2,
            _ => 0,
        };
    }

    private bool _writing;
    public bool CanEdit => !_writing && !ShowCountdown;

    partial void OnShowCountdownChanged(bool value) => OnPropertyChanged(nameof(CanEdit));

    private async Task RunWriteAsync(Func<Task> write)
    {
        if (!CanEdit) return;
        _writing = true;
        OnPropertyChanged(nameof(CanEdit));
        try
        {
            await write();
        }
        finally
        {
            _writing = false;
            OnPropertyChanged(nameof(CanEdit));
        }
    }

    public Task ApplyAsync() => RunWriteAsync(ApplyCoreAsync);
    public Task ResetToStockAsync() => RunWriteAsync(ResetCoreAsync);

    private async Task ApplyCoreAsync()
    {
        if (SelectedDevice is null || !CanWrite)
        {
            return;
        }

        GpuTuningWriteResult result = await _session.ApplyWithSafetyAsync(BuildRequest()).ConfigureAwait(true);
        if (!result.Success)
        {
            SetStatus(string.IsNullOrWhiteSpace(result.Message) ? L("GpuTuner_WriteFailed") : result.Message, error: true);
            return;
        }

        StartCountdown();
        await RefreshSnapshotAsync(applySliderValues: true).ConfigureAwait(true);
    }

    private async Task ResetCoreAsync()
    {
        if (SelectedDevice is null || !CanWrite)
        {
            return;
        }

        bool restoresCapturedStock = _session.ReadStock(SelectedDevice.Id) is not null;
        GpuTuningWriteResult result = await _session.ResetToStockAsync(SelectedDevice.Id).ConfigureAwait(true);
        SetStatus(result.Success ? L("GpuTuner_PresetStock") : result.Message, error: !result.Success);
        if (result.Success && restoresCapturedStock)
        {
            StartCountdown();
        }

        await RefreshSnapshotAsync(applySliderValues: true).ConfigureAwait(true);
    }

    public void SaveProfile()
    {
        if (SelectedDevice is null || !CanWrite)
        {
            return;
        }

        _session.SaveProfile(BuildProfile(kept: false));
        SetStatus(L("GpuTuner_ProfileSaved"), error: false);
    }

    public async Task KeepAsync()
    {
        StopCountdown();
        GpuTuningSavedProfile profile = BuildProfile(kept: true);
        profile.ApplyAtStartup = ApplyProfileAtStartup;
        await _session.KeepAsync(profile).ConfigureAwait(true);
    }

    public async Task RevertAsync()
    {
        _countdownTimer?.Stop();
        GpuTuningWriteResult result = await _session.RevertAsync().ConfigureAwait(true);
        if (!result.Success)
        {
            SetStatus(result.Message, error: true);
        }
        else
        {
            ShowCountdown = false;
        }

        await RefreshSnapshotAsync(applySliderValues: true).ConfigureAwait(true);
    }

    public async Task CheckAgainAsync()
    {
        await LoadAsync().ConfigureAwait(true);
    }

    partial void OnCoreValueChanged(double value) => CoreValueText = Format(value, CoreEnabled, "MHz");
    partial void OnMemoryValueChanged(double value) => MemoryValueText = Format(value, MemoryEnabled, "MHz");
    partial void OnPowerValueChanged(double value) => PowerValueText = Format(value, PowerEnabled, PowerEnabled ? "%" : string.Empty);
    partial void OnTempValueChanged(double value) => TempValueText = Format(value, TempEnabled, "°C");
    private string _fanUnit = "%";
    public bool FanSliderEnabled => FanEnabled && FanModeIndex != 0;
    public string CoreHeader => L(SelectedDevice?.ProviderKey is "amd" or "adl" ? "GpuTuner_Core" : "GpuTuner_CoreOffset");
    partial void OnFanModeIndexChanged(int value) => OnPropertyChanged(nameof(FanSliderEnabled));
    partial void OnFanValueChanged(double value) => FanValueText = Format(value, FanEnabled, _fanUnit);
    partial void OnApplyProfileAtStartupChanged(bool value)
    {
        GpuTuningSavedProfile? profile = _session.ReadProfile();
        if (profile is { Kept: true })
        {
            profile.ApplyAtStartup = value;
            _session.SaveProfile(profile);
        }
    }

    private async Task PollLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await RefreshSnapshotAsync(applySliderValues: false).ConfigureAwait(true);
                await Task.Delay(1000, cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception exception)
            {
                App.logger.Debug(exception, "[GPU Tuner] Poll failed.");
            }
        }
    }

    private async Task RefreshSnapshotAsync(bool applySliderValues)
    {
        if (SelectedDevice is null)
        {
            return;
        }

        var device = SelectedDevice;
        GpuTuningSnapshot snapshot = await _session.ReadAsync(device.Id).ConfigureAwait(true);
        if (device != SelectedDevice) return;
        // Keep the exact item from Devices selected while polling.
        OnPropertyChanged(nameof(CoreHeader));
        _fanUnit = snapshot.FanSpeed.Unit;
        UpdateSelectedGpuCard();
        SupportBadgeText = snapshot.Device.SupportLevel switch
        {
            GpuTuningSupportLevel.TuningSupported => L("GpuTuner_SupportTuning"),
            GpuTuningSupportLevel.PartialSupport => L("GpuTuner_SupportPartial"),
            _ => L("GpuTuner_SupportMonitoring"),
        };
        IsMonitoringOnly = snapshot.Device.SupportLevel == GpuTuningSupportLevel.MonitoringOnly;
        CanWrite = snapshot.Device.CanWrite;
        ShowUnsupportedWarning = !CanWrite;
        CoreStat = snapshot.Stats.CoreClock;
        MemoryStat = snapshot.Stats.MemoryClock;
        TempStat = snapshot.Stats.Temperature;
        PowerStat = snapshot.Stats.Power;
        FanStat = snapshot.Stats.Fan;
        ApiInfoMessage = string.IsNullOrWhiteSpace(snapshot.ApiStatusMessage)
            ? snapshot.Device.SupportReason
            : snapshot.ApiStatusMessage;
        HasApiInfo = !string.IsNullOrWhiteSpace(ApiInfoMessage);
        ApplyControl(snapshot.CoreClock, applySliderValues, enabled => CoreEnabled = enabled, min => CoreMin = min, max => CoreMax = max, step => CoreStep = step, value => CoreValue = value, reason => CoreLockReason = reason);
        ApplyControl(snapshot.MemoryClock, applySliderValues, enabled => MemoryEnabled = enabled, min => MemoryMin = min, max => MemoryMax = max, step => MemoryStep = step, value => MemoryValue = value, reason => MemoryLockReason = reason);
        ApplyControl(snapshot.PowerLimit, applySliderValues, enabled => PowerEnabled = enabled, min => PowerMin = min, max => PowerMax = max, step => PowerStep = step, value => PowerValue = value, reason => PowerLockReason = reason);
        ApplyControl(snapshot.TemperatureTarget, applySliderValues, enabled => TempEnabled = enabled, min => TempMin = min, max => TempMax = max, step => TempStep = step, value => TempValue = value, reason => TempLockReason = reason);
        ApplyControl(snapshot.FanSpeed, applySliderValues, enabled => FanEnabled = enabled, min => FanMin = min, max => FanMax = max, step => FanStep = step, value => FanValue = value, reason => FanLockReason = reason);
        FanAutomaticEnabled = snapshot.FanAutomaticSupported;
        FanManualEnabled = snapshot.FanManualSupported;
        FanCurveEnabled = snapshot.FanCurveSupported;
        FanCurveLockReason = snapshot.FanCurveLockReason;
        if (applySliderValues)
        {
            FanModeIndex = snapshot.CurrentFanMode switch
            {
                GpuFanMode.Manual => 1,
                GpuFanMode.CustomCurve => 2,
                _ => 0,
            };
        }

        OnPropertyChanged(nameof(FanSliderEnabled));
        OnCoreValueChanged(CoreValue);
        OnMemoryValueChanged(MemoryValue);
        OnPowerValueChanged(PowerValue);
        OnTempValueChanged(TempValue);
        OnFanValueChanged(FanValue);
        CanApply = CanWrite && (CoreEnabled || MemoryEnabled || PowerEnabled || TempEnabled || FanEnabled);
    }

    private static void ApplyControl(
        GpuTuningControl control,
        bool applyValue,
        Action<bool> setEnabled,
        Action<double> setMin,
        Action<double> setMax,
        Action<double> setStep,
        Action<double> setValue,
        Action<string> setReason)
    {
        setEnabled(control.IsSupported);
        setReason(control.IsSupported ? string.Empty : control.LockReason);
        if (!control.IsSupported)
        {
            return;
        }

        setMin(control.Min);
        setMax(Math.Max(control.Max, control.Min + 1));
        setStep(control.Step <= 0 ? 1 : control.Step);
        if (applyValue)
        {
            setValue(control.Value);
        }
    }

    private GpuTuningApplyRequest BuildRequest() => new()
    {
        DeviceId = SelectedDevice?.Id ?? string.Empty,
        Preset = SelectedPreset,
        CoreClock = CoreEnabled ? CoreValue : null,
        MemoryClock = MemoryEnabled ? MemoryValue : null,
        PowerLimit = PowerEnabled ? PowerValue : null,
        TemperatureTarget = TempEnabled ? TempValue : null,
        FanSpeed = FanEnabled ? FanValue : null,
        FanMode = FanModeIndex switch
        {
            1 => GpuFanMode.Manual,
            2 => GpuFanMode.CustomCurve,
            _ => GpuFanMode.Automatic,
        },
    };

    private GpuTuningSavedProfile BuildProfile(bool kept) => new()
    {
        DeviceId = SelectedDevice?.Id ?? string.Empty,
        DeviceName = SelectedDevice?.DisplayName ?? string.Empty,
        TuningSchemaVersion = 1,
        CoreClock = CoreEnabled ? CoreValue : null,
        MemoryClock = MemoryEnabled ? MemoryValue : null,
        PowerLimit = PowerEnabled ? PowerValue : null,
        TemperatureTarget = TempEnabled ? TempValue : null,
        FanSpeed = FanEnabled ? FanValue : null,
        FanMode = FanModeIndex switch
        {
            1 => GpuFanMode.Manual,
            2 => GpuFanMode.CustomCurve,
            _ => GpuFanMode.Automatic,
        },
        ApplyAtStartup = ApplyProfileAtStartup,
        Kept = kept,
    };

    private void StartCountdown()
    {
        _countdownSeconds = 15;
        ShowCountdown = true;
        CountdownText = string.Format(CultureInfo.CurrentCulture, L("GpuTuner_KeepCountdown"), _countdownSeconds);
        _countdownTimer ??= _dispatcherQueue.CreateTimer();
        _countdownTimer.Interval = TimeSpan.FromSeconds(1);
        _countdownTimer.Tick -= CountdownTimer_Tick;
        _countdownTimer.Tick += CountdownTimer_Tick;
        _countdownTimer.Start();
    }

    private async void CountdownTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        _countdownSeconds--;
        if (_countdownSeconds <= 0)
        {
            await RevertAsync().ConfigureAwait(true);
            return;
        }

        CountdownText = string.Format(CultureInfo.CurrentCulture, L("GpuTuner_KeepCountdown"), _countdownSeconds);
    }

    private void StopCountdown()
    {
        _countdownTimer?.Stop();
        ShowCountdown = false;
    }

    private void SetStatus(string message, bool error)
    {
        StatusMessage = message;
        HasStatus = !string.IsNullOrWhiteSpace(message);
        StatusIsError = error;
    }

    private void UpdateSelectedGpuCard()
    {
        if (SelectedDevice is null)
        {
            SelectedGpuName = L("GpuTuner_NoGpu");
            SelectedGpuIconPath = GpuVendorClassification.DefaultGpuIconPath;
            return;
        }

        SelectedGpuName = string.IsNullOrWhiteSpace(SelectedDevice.DisplayName)
            ? L("GpuTuner_NoGpu")
            : SelectedDevice.DisplayName;
        SelectedGpuIconPath = GpuVendorClassification.GetIconPath(ResolveVendor(SelectedDevice));
    }

    private static GpuVendor ResolveVendor(GpuTuningDevice device)
    {
        if (device.Vendor.Equals("NVIDIA", StringComparison.OrdinalIgnoreCase))
        {
            return GpuVendor.Nvidia;
        }

        if (device.Vendor.Equals("AMD", StringComparison.OrdinalIgnoreCase))
        {
            return GpuVendor.Amd;
        }

        if (device.Vendor.Equals("Intel", StringComparison.OrdinalIgnoreCase))
        {
            return GpuVendor.Intel;
        }

        return GpuVendorClassification.GetVendor(device.DisplayName, device.Id);
    }

    private static string Format(double value, bool enabled, string unit) =>
        enabled ? $"{value.ToString("0.##", CultureInfo.CurrentCulture)} {unit}".Trim() : "—";

    private static string L(string key) => App.GetValueFromItemList(key);
}
