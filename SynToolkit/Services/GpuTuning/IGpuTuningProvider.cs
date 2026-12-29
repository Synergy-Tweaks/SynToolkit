#nullable enable

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SynToolkit.Models.GpuTuning;

namespace SynToolkit.Services.GpuTuning;

public interface IGpuTuningProvider
{
    string ProviderKey { get; }

    Task<IReadOnlyList<GpuTuningDevice>> DiscoverAsync(CancellationToken cancellationToken = default);

    Task<GpuTuningSnapshot> ReadAsync(string deviceId, CancellationToken cancellationToken = default);

    Task<GpuTuningWriteResult> ApplyAsync(GpuTuningApplyRequest request, CancellationToken cancellationToken = default);

    Task<GpuTuningWriteResult> ResetToStockAsync(string deviceId, CancellationToken cancellationToken = default);

    Task<GpuTuningApplyRequest?> CaptureCurrentAsync(string deviceId, CancellationToken cancellationToken = default);
}
