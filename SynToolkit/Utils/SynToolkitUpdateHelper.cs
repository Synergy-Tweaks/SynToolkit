#nullable enable

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SynToolkit.Services.SynergyOsUpdate;
using SynToolkit.Services.SynToolkitUpdate;

namespace SynToolkit.Utils
{
    public sealed record SynToolkitUpdateStatus(
        Version CurrentVersion,
        Version? AvailableVersion,
        string? DownloadUrl,
        long? ExpectedSize = null,
        string? ExpectedDigest = null,
        string? ReleaseNotes = null)
    {
        /// <summary>
        /// Uses the same SemVer comparison as the SynToolkit update notice
        /// (4-part assembly versions vs 3-part tags compare correctly).
        /// </summary>
        public bool IsUpdateAvailable =>
            AvailableVersion is not null &&
            !string.IsNullOrWhiteSpace(DownloadUrl) &&
            SynToolkit.Services.SynToolkitUpdate.SynToolkitVersionSync.IsUpdateAvailable(
                AvailableVersion.ToString(),
                CurrentVersion.ToString());
    }

    public static class SynToolkitUpdateHelper
    {
        private const string LatestReleaseUrl = "https://api.github.com/repos/Synergy-Tweaks/SynToolkit/releases/latest";
        private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(15);
        private static readonly HttpClient Client = CreateHttpClient();
        private static readonly SemaphoreSlim UpdateCheckGate = new(1, 1);
        private static SynToolkitUpdateStatus? _cachedStatus;
        private static DateTimeOffset _cacheExpiresUtc;

        public static async Task<SynToolkitUpdateStatus> CheckUpdatesAsync(
            bool forceRefresh = false,
            CancellationToken cancellationToken = default)
        {
            if (!forceRefresh && _cachedStatus is not null && DateTimeOffset.UtcNow < _cacheExpiresUtc)
            {
                return _cachedStatus;
            }

            await UpdateCheckGate.WaitAsync(cancellationToken);
            try
            {
                if (!forceRefresh && _cachedStatus is not null && DateTimeOffset.UtcNow < _cacheExpiresUtc)
                {
                    return _cachedStatus;
                }

                Version currentVersion = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);
                string json = await Client.GetStringAsync(LatestReleaseUrl, cancellationToken);
                using JsonDocument release = JsonDocument.Parse(json);

                (string? assetName, string? downloadUrl, long? size, string? digest) = release.RootElement
                    .GetProperty("assets")
                    .EnumerateArray()
                    .Select(asset =>
                    {
                        string? name = asset.TryGetProperty("name", out JsonElement nameProperty)
                            ? nameProperty.GetString()
                            : null;
                        string? url = asset.TryGetProperty("browser_download_url", out JsonElement urlProperty)
                            ? urlProperty.GetString()
                            : null;
                        long? length = asset.TryGetProperty("size", out JsonElement sizeProperty)
                            && sizeProperty.TryGetInt64(out long parsedSize)
                                ? parsedSize
                                : null;
                        string? assetDigest = asset.TryGetProperty("digest", out JsonElement digestProperty)
                            ? digestProperty.GetString()
                            : null;
                        return (name, url, length, assetDigest);
                    })
                    .Where(asset => IsSetupExecutable(asset.name) && UpdatePackageDownloader.IsTrustedDownloadUrl(asset.url))
                    .FirstOrDefault();

                // Take the version from the same asset that will be executed, so
                // the download and the version check can never disagree.
                Version? version = assetName is not null && TryGetSetupVersion(assetName, out Version? assetVersion)
                    ? assetVersion
                    : TryResolveReleaseVersion(release.RootElement, out Version? resolved)
                        ? resolved
                        : null;

                string? notes = release.RootElement.TryGetProperty("body", out JsonElement body) &&
                    body.ValueKind == JsonValueKind.String
                        ? body.GetString()
                        : null;

                _cachedStatus = new SynToolkitUpdateStatus(currentVersion, version, downloadUrl, size, digest, notes);
                _cacheExpiresUtc = DateTimeOffset.UtcNow.Add(CacheDuration);
                return _cachedStatus;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "Failed to check for SynToolkit updates.");
                Version currentVersion = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);
                _cachedStatus = new SynToolkitUpdateStatus(currentVersion, null, null);
                _cacheExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(2);
                return _cachedStatus;
            }
            finally
            {
                UpdateCheckGate.Release();
            }
        }

        /// <summary>
        /// Downloads and verifies the latest installer, starts it and closes the app.
        /// Canceling has no effect once the installer has started.
        /// </summary>
        public static async Task<UpdateInstallOutcome> InstallUpdateAsync(
            IProgress<UpdateInstallProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            string tempDirectory = Path.Combine(Path.GetTempPath(), "SynToolkit", Guid.NewGuid().ToString("N"));
            string installerPath = Path.Combine(tempDirectory, "SynToolkit-Setup.exe");
            bool installerStarted = false;

            try
            {
                SynToolkitUpdateStatus status = await CheckUpdatesAsync(cancellationToken: cancellationToken);
                if (!status.IsUpdateAvailable)
                {
                    // A failed check is cached for a while, so ask again before giving up.
                    status = await CheckUpdatesAsync(forceRefresh: true, cancellationToken);
                }

                if (!status.IsUpdateAvailable || string.IsNullOrWhiteSpace(status.DownloadUrl))
                {
                    App.logger.Warn("[Update] No installable SynToolkit release was found.");
                    return UpdateInstallOutcome.Failed;
                }

                Directory.CreateDirectory(tempDirectory);
                await UpdatePackageDownloader.DownloadAsync(
                    Client,
                    status.DownloadUrl,
                    status.ExpectedSize,
                    status.ExpectedDigest,
                    installerPath,
                    progress,
                    cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new UpdateInstallProgress(UpdateInstallStage.Starting));

                using Process? installerProcess = Process.Start(new ProcessStartInfo
                {
                    FileName = installerPath,
                    // RELAUNCH is read by Installer/setup.iss; older installers ignore it.
                    Arguments = "/SILENT /NORESTART /RELAUNCH=1",
                    WorkingDirectory = tempDirectory,
                    UseShellExecute = true
                });

                if (installerProcess is null)
                {
                    throw new InvalidOperationException("The downloaded SynToolkit installer could not be started.");
                }

                installerStarted = true;

                // Give the installer a moment to fail fast (blocked, bad args), but
                // don't hold the app open while it replaces our files.
                using (CancellationTokenSource settleGate = new(TimeSpan.FromSeconds(10)))
                {
                    try
                    {
                        await installerProcess.WaitForExitAsync(settleGate.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        // Still installing; hand over to it.
                    }
                }

                if (installerProcess.HasExited && installerProcess.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        $"The SynToolkit installer stopped with exit code {installerProcess.ExitCode}.");
                }

                App.ShutdownApplication();
                return UpdateInstallOutcome.Started;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return UpdateInstallOutcome.Canceled;
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "Failed to install the SynToolkit update.");
                return UpdateInstallOutcome.Failed;
            }
            finally
            {
                if (!installerStarted)
                {
                    TryDeleteDirectory(tempDirectory);
                }
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }
            }
            catch (Exception exception)
            {
                App.logger.Debug(exception, "[Update] Could not clean up {Path}.", path);
            }
        }

        /// <summary>
        /// Resolves the release version the same way Needs Attention does:
        /// installer asset name first, then the release tag. Shared with the
        /// SynToolkit update notice so both signals agree.
        /// </summary>
        public static bool TryResolveReleaseVersion(JsonElement release, out Version? version)
        {
            version = null;

            if (release.TryGetProperty("assets", out JsonElement assets) &&
                assets.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assets.EnumerateArray())
                {
                    string? name = asset.TryGetProperty("name", out JsonElement nameProperty)
                        ? nameProperty.GetString()
                        : null;
                    if (TryGetSetupVersion(name, out Version? assetVersion) && assetVersion is not null)
                    {
                        version = assetVersion;
                        return true;
                    }
                }
            }

            return TryGetReleaseTagVersion(release, out version) && version is not null;
        }

        /// <summary>
        /// Normalized display string for the same rules as <see cref="TryResolveReleaseVersion"/>.
        /// </summary>
        public static string? TryResolveReleaseVersionDisplay(JsonElement release)
        {
            if (!TryResolveReleaseVersion(release, out Version? version) || version is null)
            {
                return null;
            }

            return SynergyOsSemVer.NormalizeDisplay(version.ToString());
        }

        private static bool IsSetupExecutable(string? assetName) =>
            !string.IsNullOrWhiteSpace(assetName) &&
            assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            assetName.StartsWith("SynToolkit-Setup", StringComparison.OrdinalIgnoreCase);

        private static bool TryGetSetupVersion(string? assetName, out Version? version)
        {
            version = null;
            if (!IsSetupExecutable(assetName) || assetName is null)
            {
                return false;
            }

            Match versionMatch = Regex.Match(
                assetName,
                @"(?<!\d)(?<version>\d+\.\d+(?:\.\d+){0,2})(?!\d)",
                RegexOptions.CultureInvariant);
            if (!versionMatch.Success)
            {
                return false;
            }

            string? normalized = SynergyOsSemVer.NormalizeDisplay(versionMatch.Groups["version"].Value);
            return normalized is not null && Version.TryParse(normalized, out version);
        }

        private static bool TryGetReleaseTagVersion(JsonElement release, out Version? version)
        {
            version = null;
            string? tag = release.TryGetProperty("tag_name", out JsonElement tagProperty)
                ? tagProperty.GetString()
                : null;
            string? normalized = SynergyOsSemVer.NormalizeDisplay(tag);
            return normalized is not null && Version.TryParse(normalized, out version);
        }

        private static HttpClient CreateHttpClient()
        {
            HttpClient client = new()
            {
                Timeout = TimeSpan.FromSeconds(10)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SynToolkit/1.9");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }
    }
}
