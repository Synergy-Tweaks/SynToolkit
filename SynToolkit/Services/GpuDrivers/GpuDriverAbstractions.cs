#nullable enable

using SynToolkit.Models.GpuDrivers;
using SynToolkit.Utils;

namespace SynToolkit.Services.GpuDrivers;

public interface IGpuDriverCatalogService
{
    Task<IReadOnlyList<GpuDeviceInfo>> GetGpuDevicesAsync();
    Task<GpuDriverLookupResult> GetDriversAsync(GpuDeviceInfo device);
}

public interface IGpuDriverPackageService
{
    Task<GpuPreparedPackage> PreparePackageAsync(
        GpuDriverOption driver,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);

    Task<GpuPreparedPackage> ImportAmdInstallerAsync(
        string installerPath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);

    Task<GpuPreparedPackage> ImportAmdExtractedFolderAsync(
        string folderPath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);

    AmdPackageMatchSummary EvaluateAmdPackageMatch(IEnumerable<GpuPackageComponent> components);

    IReadOnlyList<GpuPackageComponent> GetPackageComponents(
        GpuDriverCatalogVendor vendor,
        string extractedPath,
        bool selectPreset);

    IReadOnlyList<GpuPackageComponent> ResolveInstallComponents(
        GpuPreparedPackage package,
        GpuDebloatMode mode);

    Task RefreshPreparedPackageAsync(
        GpuPreparedPackage package,
        CancellationToken cancellationToken = default);

    void ApplyDebloat(
        GpuDriverCatalogVendor vendor,
        string extractedPath,
        IEnumerable<GpuPackageComponent> components);

    void LaunchExtractedSetup(GpuDriverCatalogVendor vendor, string extractedPath);
}

public sealed class GpuDriverCatalogService : IGpuDriverCatalogService
{
    // Win32_PnPSignedDriver WMI queries take seconds; cache the device list in
    // this singleton so page revisits don't re-run discovery. Short TTL keeps
    // HasInstalledDriver fresh after a driver install.
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(2);
    private readonly ExpiringCache<IReadOnlyList<GpuDeviceInfo>> _deviceCache = new(CacheTtl);

    public async Task<IReadOnlyList<GpuDeviceInfo>> GetGpuDevicesAsync()
    {
        if (_deviceCache.Peek() is { } cachedDevices)
        {
            return cachedDevices;
        }

        IReadOnlyList<GpuDeviceInfo> devices = await GpuDriverService.GetGpuDevicesAsync();
        _deviceCache.Store(devices);

        return devices;
    }

    public Task<GpuDriverLookupResult> GetDriversAsync(GpuDeviceInfo device) => GpuDriverService.GetDriversAsync(device);
}

public sealed class GpuDriverPackageService : IGpuDriverPackageService
{
    public Task<GpuPreparedPackage> PreparePackageAsync(
        GpuDriverOption driver,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default) =>
        GpuDriverService.PreparePackageAsync(driver, progress, cancellationToken);

    public Task<GpuPreparedPackage> ImportAmdInstallerAsync(
        string installerPath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default) =>
        GpuDriverService.ImportAmdInstallerAsync(installerPath, progress, cancellationToken);

    public Task<GpuPreparedPackage> ImportAmdExtractedFolderAsync(
        string folderPath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default) =>
        GpuDriverService.ImportAmdExtractedFolderAsync(folderPath, progress, cancellationToken);

    public AmdPackageMatchSummary EvaluateAmdPackageMatch(IEnumerable<GpuPackageComponent> components) =>
        GpuDriverService.EvaluateAmdPackageMatch(components);

    public IReadOnlyList<GpuPackageComponent> GetPackageComponents(
        GpuDriverCatalogVendor vendor,
        string extractedPath,
        bool selectPreset) =>
        GpuDriverService.GetPackageComponents(vendor, extractedPath, selectPreset);

    public IReadOnlyList<GpuPackageComponent> ResolveInstallComponents(
        GpuPreparedPackage package,
        GpuDebloatMode mode) =>
        GpuDriverService.ResolveInstallComponents(package, mode);

    public async Task RefreshPreparedPackageAsync(
        GpuPreparedPackage package,
        CancellationToken cancellationToken = default)
    {
        if (package.Vendor == GpuDriverCatalogVendor.Amd)
        {
            await GpuDriverService.RefreshAmdPreparedPackageAsync(package, cancellationToken);
            return;
        }

        await GpuDriverService.EnsureFreshNvidiaExtractAsync(package.InstallerPath, package.ExtractedPath, cancellationToken);
    }

    public void ApplyDebloat(
        GpuDriverCatalogVendor vendor,
        string extractedPath,
        IEnumerable<GpuPackageComponent> components) =>
        GpuDriverService.ApplyDebloat(vendor, extractedPath, components);

    public void LaunchExtractedSetup(GpuDriverCatalogVendor vendor, string extractedPath) =>
        GpuDriverService.LaunchExtractedSetup(vendor, extractedPath);
}
