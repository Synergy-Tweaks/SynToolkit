#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SynToolkit.Models.GpuTuning;

namespace SynToolkit.Services.GpuTuning;

public sealed class GpuTuningSafetyStore
{
    private static readonly JsonSerializerSettings JsonSettings = new()
    {
        Formatting = Formatting.Indented,
        NullValueHandling = NullValueHandling.Ignore,
    };

    public string DirectoryPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SynToolkit",
        "GpuTuner");

    private string PendingPath => Path.Combine(DirectoryPath, "pending.json");
    private string ProfilePath => Path.Combine(DirectoryPath, "profile.json");
    private string StockPath => Path.Combine(DirectoryPath, "stock.json");

    public void WritePending(GpuTuningPendingState state)
    {
        Directory.CreateDirectory(DirectoryPath);
        state.Pending = true;
        state.WrittenUtc = DateTimeOffset.UtcNow;
        File.WriteAllText(PendingPath, JsonConvert.SerializeObject(state, JsonSettings));
    }

    public GpuTuningPendingState? ReadPending()
    {
        try
        {
            if (!File.Exists(PendingPath))
            {
                return null;
            }

            GpuTuningPendingState? state = JsonConvert.DeserializeObject<GpuTuningPendingState>(File.ReadAllText(PendingPath));
            return state is { Pending: true } ? state : null;
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, "[GPU Tuner] Pending state could not be read.");
            return null;
        }
    }

    public void ClearPending()
    {
        try
        {
            if (File.Exists(PendingPath))
            {
                File.Delete(PendingPath);
            }
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, "[GPU Tuner] Pending state could not be cleared.");
        }
    }

    public void SaveProfile(GpuTuningSavedProfile profile)
    {
        Directory.CreateDirectory(DirectoryPath);
        File.WriteAllText(ProfilePath, JsonConvert.SerializeObject(profile, JsonSettings));
    }

    public GpuTuningSavedProfile? ReadProfile()
    {
        try
        {
            if (!File.Exists(ProfilePath))
            {
                return null;
            }

            return JsonConvert.DeserializeObject<GpuTuningSavedProfile>(File.ReadAllText(ProfilePath));
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, "[GPU Tuner] Saved profile could not be read.");
            return null;
        }
    }

    public void SaveStock(GpuTuningSavedProfile profile)
    {
        List<GpuTuningSavedProfile> stocks = ReadAllStock();
        stocks.RemoveAll(item => string.Equals(item.DeviceId, profile.DeviceId, StringComparison.OrdinalIgnoreCase));
        stocks.Add(profile);
        Directory.CreateDirectory(DirectoryPath);
        File.WriteAllText(StockPath, JsonConvert.SerializeObject(stocks, JsonSettings));
    }

    public GpuTuningSavedProfile? ReadStock(string deviceId) =>
        ReadAllStock().FirstOrDefault(item => string.Equals(item.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));

    private List<GpuTuningSavedProfile> ReadAllStock()
    {
        try
        {
            if (!File.Exists(StockPath))
            {
                return [];
            }

            return JsonConvert.DeserializeObject<List<GpuTuningSavedProfile>>(File.ReadAllText(StockPath)) ?? [];
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, "[GPU Tuner] Stock GPU settings could not be read.");
            return [];
        }
    }
}
