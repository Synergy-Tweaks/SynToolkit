#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SynToolkit.Services
{
    /// <summary>
    /// Manages portable applications downloaded from GitHub releases.
    /// Apps are installed to %LocalAppData%\SynToolkit\Apps\{AppName}\.
    /// </summary>
    public sealed class PortableAppService
    {
        private static readonly TimeSpan SetupTimeout = TimeSpan.FromMinutes(30);
        private static readonly HttpClient GitHubClient = CreateGitHubClient();
        private static readonly string PortableAppsRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SynToolkit",
            "Apps");

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        /// <summary>
        /// Downloads and installs a portable app from GitHub releases.
        /// </summary>
        public async Task<PortableAppInstallResult> InstallAsync(
            PortableAppDefinition definition,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(definition);

            try
            {
                // Fetch the latest release from GitHub
                GitHubRelease release = await GetLatestReleaseAsync(
                    definition.GitHubOwner,
                    definition.GitHubRepo,
                    cancellationToken);

                // Find the matching asset (exact name, or a versioned filename pattern).
                GitHubAsset? asset = FindReleaseAsset(release, definition);

                if (asset == null || string.IsNullOrWhiteSpace(asset.BrowserDownloadUrl) || string.IsNullOrWhiteSpace(asset.Name))
                {
                    string expectedAsset = string.IsNullOrWhiteSpace(definition.AssetNamePattern)
                        ? definition.AssetName
                        : definition.AssetNamePattern;
                    return new PortableAppInstallResult(
                        false,
                        $"Release asset '{expectedAsset}' not found in the latest release.");
                }

                // Prepare install directory
                string appDirectory = GetAppDirectory(definition.AppName);
                Directory.CreateDirectory(appDirectory);

                string targetPath = Path.Combine(appDirectory, definition.ExecutableName);
                string tempPath = Path.Combine(appDirectory, asset.Name + ".download");

                try
                {
                    // Download the asset
                    progress?.Report(0.1);
                    await DownloadFileAsync(asset.BrowserDownloadUrl, tempPath, progress, cancellationToken);
                    progress?.Report(0.8);

                    // A truncated download used to be accepted when the release
                    // published no digest.
                    long downloadedSize = new FileInfo(tempPath).Length;
                    if (asset.Size > 0 && downloadedSize != asset.Size)
                    {
                        return new PortableAppInstallResult(
                            false,
                            $"Download incomplete: expected {asset.Size} bytes, got {downloadedSize}.");
                    }

                    // Verify SHA-256 if provided in release metadata
                    string? expectedSha256 = asset.Digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true
                        ? asset.Digest.Substring(7)
                        : definition.ExpectedSha256;

                    if (!string.IsNullOrWhiteSpace(expectedSha256))
                    {
                        string actualSha256 = await ComputeSha256Async(tempPath, cancellationToken);
                        if (!actualSha256.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
                        {
                            File.Delete(tempPath);
                            return new PortableAppInstallResult(
                                false,
                                $"SHA-256 verification failed. Expected: {expectedSha256}, Got: {actualSha256}");
                        }
                    }

                    progress?.Report(0.9);

                    if (IsArchiveAsset(asset.Name))
                    {
                        PortableAppInstallResult? extractResult = await ExtractArchiveToAppDirectoryAsync(
                            tempPath,
                            asset.Name,
                            appDirectory,
                            definition.ExecutableName,
                            cancellationToken);
                        if (extractResult != null)
                        {
                            return extractResult;
                        }
                    }
                    else
                    {
                        // Move to final location (overwrite if exists)
                        if (File.Exists(targetPath))
                        {
                            File.Delete(targetPath);
                        }
                        File.Move(tempPath, targetPath);
                    }

                    // Read existing metadata to check if user deleted shortcuts
                    PortableAppMetadata? existingMetadata = await ReadInstallMetadataAsync(definition.AppName, cancellationToken);
                    bool userDeletedDesktopShortcut = existingMetadata?.UserDeletedDesktopShortcut ?? false;
                    bool userDeletedStartMenuShortcut = existingMetadata?.UserDeletedStartMenuShortcut ?? false;

                    // Create shortcuts if enabled and user hasn't deleted them
                    bool desktopShortcutCreated = false;
                    bool startMenuShortcutCreated = false;
                    string? shortcutError = null;

                    if (definition.CreateDesktopShortcut)
                    {
                        // Check if desktop shortcut was previously created and now deleted by user
                        string desktopShortcutPath = GetDesktopShortcutPath(definition.AppName);
                        if (existingMetadata?.DesktopShortcutCreated == true && !File.Exists(desktopShortcutPath))
                        {
                            userDeletedDesktopShortcut = true;
                        }

                        // Only create if user hasn't deliberately deleted it
                        if (!userDeletedDesktopShortcut)
                        {
                            (desktopShortcutCreated, shortcutError) = TryCreateShortcut(
                                desktopShortcutPath,
                                targetPath,
                                appDirectory,
                                definition.AppName,
                                definition.RequiresElevation);
                        }

                        // Check if start menu shortcut was previously created and now deleted by user
                        string startMenuShortcutPath = GetStartMenuShortcutPath(definition.AppName);
                        if (existingMetadata?.StartMenuShortcutCreated == true && !File.Exists(startMenuShortcutPath))
                        {
                            userDeletedStartMenuShortcut = true;
                        }

                        // Only create if user hasn't deliberately deleted it
                        if (!userDeletedStartMenuShortcut)
                        {
                            (startMenuShortcutCreated, string? startMenuError) = TryCreateShortcut(
                                startMenuShortcutPath,
                                targetPath,
                                appDirectory,
                                definition.AppName,
                                definition.RequiresElevation);
                            if (!startMenuShortcutCreated && shortcutError == null)
                            {
                                shortcutError = startMenuError;
                            }
                        }
                    }

                    // Save metadata for version tracking
                    await SaveInstallMetadataAsync(
                        definition.AppName,
                        release.TagName ?? "unknown",
                        asset.BrowserDownloadUrl,
                        desktopShortcutCreated || (existingMetadata?.DesktopShortcutCreated ?? false),
                        startMenuShortcutCreated || (existingMetadata?.StartMenuShortcutCreated ?? false),
                        userDeletedDesktopShortcut,
                        userDeletedStartMenuShortcut,
                        cancellationToken);

                    progress?.Report(1.0);

                    // Build result message
                    string message = $"Installed {definition.AppName} {release.TagName}";
                    string? shortcutNote = null;
                    if (definition.CreateDesktopShortcut)
                    {
                        if (desktopShortcutCreated || startMenuShortcutCreated)
                        {
                            shortcutNote = "Desktop shortcut created.";
                        }
                        else if (userDeletedDesktopShortcut && userDeletedStartMenuShortcut)
                        {
                            shortcutNote = null; // User deleted both, don't mention
                        }
                        else if (shortcutError != null)
                        {
                            shortcutNote = $"Shortcut could not be created: {shortcutError}";
                        }
                    }

                    return new PortableAppInstallResult(
                        true,
                        message,
                        release.TagName,
                        targetPath,
                        desktopShortcutCreated,
                        startMenuShortcutCreated,
                        shortcutError);
                }
                finally
                {
                    // Clean up temp file if it exists
                    if (File.Exists(tempPath))
                    {
                        try { File.Delete(tempPath); } catch { /* ignore */ }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (HttpRequestException exception)
            {
                App.logger.Error(exception, "[PortableApp] Network error installing {AppName}", definition.AppName);
                return new PortableAppInstallResult(false, $"Network error: {exception.Message}");
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "[PortableApp] Failed to install {AppName}", definition.AppName);
                return new PortableAppInstallResult(false, exception.Message);
            }
        }

        /// <summary>
        /// Downloads a machine-wide setup from GitHub releases, verifies SHA256SUMS.txt,
        /// and runs the installer silently with elevation when required.
        /// </summary>
        public async Task<PortableAppInstallResult> InstallGitHubSetupAsync(
            GitHubSetupDefinition definition,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(definition);

            string? platformBlockReason = GetGitHubSetupUnavailableReason(definition);
            if (!string.IsNullOrWhiteSpace(platformBlockReason))
            {
                return new PortableAppInstallResult(false, platformBlockReason);
            }

            string tempDirectory = Path.Combine(Path.GetTempPath(), "SynToolkit", "GitHubSetup", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);

            try
            {
                progress?.Report(0.05);
                GitHubRelease release = await GetLatestReleaseAsync(
                    definition.GitHubOwner,
                    definition.GitHubRepo,
                    cancellationToken);

                GitHubAsset? setupAsset = release.Assets?.FirstOrDefault(asset =>
                    !string.IsNullOrWhiteSpace(asset.Name) &&
                    Regex.IsMatch(asset.Name, definition.AssetNamePattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

                if (setupAsset == null || string.IsNullOrWhiteSpace(setupAsset.BrowserDownloadUrl) || string.IsNullOrWhiteSpace(setupAsset.Name))
                {
                    return new PortableAppInstallResult(
                        false,
                        $"No release asset matching '{definition.AssetNamePattern}' was found.");
                }

                GitHubAsset? sumsAsset = release.Assets?.FirstOrDefault(asset =>
                    asset.Name?.Equals(definition.Sha256SumsAssetName, StringComparison.OrdinalIgnoreCase) == true);

                if (sumsAsset == null || string.IsNullOrWhiteSpace(sumsAsset.BrowserDownloadUrl))
                {
                    return new PortableAppInstallResult(
                        false,
                        $"Release asset '{definition.Sha256SumsAssetName}' was missing, so the installer was not run.");
                }

                string setupPath = Path.Combine(tempDirectory, setupAsset.Name);
                string sumsPath = Path.Combine(tempDirectory, definition.Sha256SumsAssetName);

                progress?.Report(0.1);
                await DownloadFileAsync(setupAsset.BrowserDownloadUrl, setupPath, progress, cancellationToken);

                long downloadedSize = new FileInfo(setupPath).Length;
                if (setupAsset.Size > 0 && downloadedSize != setupAsset.Size)
                {
                    TryDeleteFile(setupPath);
                    return new PortableAppInstallResult(
                        false,
                        $"Download incomplete: expected {setupAsset.Size} bytes, got {downloadedSize}.");
                }

                progress?.Report(0.82);
                await DownloadFileAsync(sumsAsset.BrowserDownloadUrl, sumsPath, progress: null, cancellationToken);

                string? expectedSha256 = await TryReadSha256FromSumsFileAsync(sumsPath, setupAsset.Name, cancellationToken);
                if (string.IsNullOrWhiteSpace(expectedSha256))
                {
                    TryDeleteFile(setupPath);
                    return new PortableAppInstallResult(
                        false,
                        $"No SHA-256 entry for '{setupAsset.Name}' was found in {definition.Sha256SumsAssetName}.");
                }

                string actualSha256 = await ComputeSha256Async(setupPath, cancellationToken);
                if (!actualSha256.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(setupPath);
                    return new PortableAppInstallResult(
                        false,
                        $"SHA-256 verification failed. Expected: {expectedSha256}, Got: {actualSha256}");
                }

                progress?.Report(0.9);
                cancellationToken.ThrowIfCancellationRequested();
                int exitCode = await RunElevatedSetupAsync(setupPath, definition.SilentArguments);

                if (exitCode != 0)
                {
                    // 1223 = ERROR_CANCELLED (UAC prompt declined).
                    string message = unchecked((uint)exitCode) == 1223
                        ? "Installation was cancelled at the elevation prompt."
                        : $"Installer exited with code {exitCode}.";
                    return new PortableAppInstallResult(false, message);
                }

                progress?.Report(1.0);
                return new PortableAppInstallResult(
                    true,
                    $"Installed {definition.AppName} {release.TagName}",
                    release.TagName);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (HttpRequestException exception)
            {
                App.logger.Error(exception, "[GitHubSetup] Network error installing {AppName}", definition.AppName);
                string message = exception.StatusCode == System.Net.HttpStatusCode.Forbidden
                    ? "GitHub rate limit or access was denied. Try again later."
                    : $"Network error: {exception.Message}";
                return new PortableAppInstallResult(false, message);
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "[GitHubSetup] Failed to install {AppName}", definition.AppName);
                return new PortableAppInstallResult(false, exception.Message);
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDirectory))
                    {
                        Directory.Delete(tempDirectory, recursive: true);
                    }
                }
                catch
                {
                    // Temp leftovers are fine; avoid failing a successful install over cleanup.
                }
            }
        }

        /// <summary>
        /// Returns a platform block reason, or null when the GitHub setup app can install here.
        /// </summary>
        public static string? GetGitHubSetupUnavailableReason(GitHubSetupDefinition definition)
        {
            ArgumentNullException.ThrowIfNull(definition);

            if (definition.RequireX64 &&
                (!Environment.Is64BitOperatingSystem || !Environment.Is64BitProcess))
            {
                return "Requires 64-bit Windows (x64).";
            }

            if (WindowsVersionService.Build < definition.MinimumWindowsBuild)
            {
                return $"Requires Windows 10 build {definition.MinimumWindowsBuild} or newer.";
            }

            return null;
        }

        /// <summary>
        /// Reads the latest GitHub release tag for update comparisons.
        /// </summary>
        public async Task<string?> GetLatestReleaseTagAsync(
            string owner,
            string repo,
            CancellationToken cancellationToken = default)
        {
            try
            {
                GitHubRelease release = await GetLatestReleaseAsync(owner, repo, cancellationToken);
                return release.TagName;
            }
            catch (Exception exception)
            {
                App.logger.Debug(exception, "[GitHubSetup] Unable to read latest release for {Owner}/{Repo}.", owner, repo);
                return null;
            }
        }

        /// <summary>
        /// Checks if a portable app is installed.
        /// </summary>
        public Task<PortableAppStatus> GetStatusAsync(
            PortableAppDefinition definition,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(definition);

            string appDirectory = GetAppDirectory(definition.AppName);
            string executablePath = GetExecutablePath(definition);

            if (!File.Exists(executablePath))
            {
                return Task.FromResult(new PortableAppStatus(false, null, null, false));
            }

            // Read installed version from metadata
            string? installedVersion = null;
            string metadataPath = Path.Combine(appDirectory, "install.json");
            if (File.Exists(metadataPath))
            {
                try
                {
                    string json = File.ReadAllText(metadataPath);
                    PortableAppMetadata? metadata = JsonSerializer.Deserialize<PortableAppMetadata>(json, JsonOptions);
                    installedVersion = metadata?.Version;
                }
                catch (Exception exception)
                {
                    App.logger.Debug(exception, "[PortableApp] Failed to read metadata for {AppName}", definition.AppName);
                }
            }

            return Task.FromResult(new PortableAppStatus(true, installedVersion, null, false));
        }

        /// <summary>
        /// Checks if an update is available for a portable app.
        /// </summary>
        public async Task<PortableAppStatus> CheckForUpdateAsync(
            PortableAppDefinition definition,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(definition);

            PortableAppStatus currentStatus = await GetStatusAsync(definition, cancellationToken);
            if (!currentStatus.IsInstalled)
            {
                return currentStatus;
            }

            try
            {
                GitHubRelease release = await GetLatestReleaseAsync(
                    definition.GitHubOwner,
                    definition.GitHubRepo,
                    cancellationToken);

                string? availableVersion = release.TagName;
                bool isUpdateAvailable = !string.IsNullOrWhiteSpace(availableVersion) &&
                    !string.Equals(currentStatus.InstalledVersion, availableVersion, StringComparison.OrdinalIgnoreCase);

                return new PortableAppStatus(
                    true,
                    currentStatus.InstalledVersion,
                    availableVersion,
                    isUpdateAvailable);
            }
            catch (Exception exception)
            {
                App.logger.Debug(exception, "[PortableApp] Failed to check for updates for {AppName}", definition.AppName);
                return currentStatus;
            }
        }

        /// <summary>
        /// Uninstalls a portable app by removing its directory and shortcuts.
        /// </summary>
        public Task<PortableAppInstallResult> UninstallAsync(
            PortableAppDefinition definition,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(definition);

            try
            {
                // Move the directory out of the way before deleting: a rename fails
                // atomically when a file is locked, whereas a recursive delete can
                // remove part of the app and then fail.
                string appDirectory = GetAppDirectory(definition.AppName);
                if (Directory.Exists(appDirectory))
                {
                    string doomedDirectory = appDirectory + ".uninstalling-" + Guid.NewGuid().ToString("N");
                    Directory.Move(appDirectory, doomedDirectory);
                    try
                    {
                        Directory.Delete(doomedDirectory, recursive: true);
                    }
                    catch (Exception exception)
                    {
                        // The app is already gone from its install path; leave the
                        // leftover for the next cleanup instead of failing the uninstall.
                        App.logger.Warn(exception, "[PortableApp] Leftover uninstall directory: {Path}", doomedDirectory);
                    }
                }

                // Delete desktop shortcut
                string desktopShortcutPath = GetDesktopShortcutPath(definition.AppName);
                if (File.Exists(desktopShortcutPath))
                {
                    try
                    {
                        File.Delete(desktopShortcutPath);
                    }
                    catch (Exception exception)
                    {
                        App.logger.Debug(exception, "[PortableApp] Failed to delete desktop shortcut for {AppName}", definition.AppName);
                    }
                }

                // Delete start menu shortcut
                string startMenuShortcutPath = GetStartMenuShortcutPath(definition.AppName);
                if (File.Exists(startMenuShortcutPath))
                {
                    try
                    {
                        File.Delete(startMenuShortcutPath);
                    }
                    catch (Exception exception)
                    {
                        App.logger.Debug(exception, "[PortableApp] Failed to delete start menu shortcut for {AppName}", definition.AppName);
                    }
                }

                return Task.FromResult(new PortableAppInstallResult(true, $"Uninstalled {definition.AppName}"));
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "[PortableApp] Failed to uninstall {AppName}", definition.AppName);
                return Task.FromResult(new PortableAppInstallResult(false, exception.Message));
            }
        }

        /// <summary>
        /// Checks if a desktop shortcut exists for a portable app.
        /// </summary>
        public bool DesktopShortcutExists(PortableAppDefinition definition)
        {
            ArgumentNullException.ThrowIfNull(definition);
            return File.Exists(GetDesktopShortcutPath(definition.AppName));
        }

        /// <summary>
        /// Creates or removes the desktop shortcut for an installed portable app.
        /// </summary>
        public bool SetDesktopShortcutEnabled(PortableAppDefinition definition, bool enabled)
        {
            ArgumentNullException.ThrowIfNull(definition);

            if (!enabled)
            {
                return TryDeleteDesktopShortcut(definition.AppName);
            }

            string executablePath = GetExecutablePath(definition);
            if (!File.Exists(executablePath))
            {
                return false;
            }

            try
            {
                Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType is null)
                {
                    return false;
                }

                dynamic shell = Activator.CreateInstance(shellType)!;
                try
                {
                    dynamic shortcut = shell.CreateShortcut(GetDesktopShortcutPath(definition.AppName));
                    try
                    {
                        shortcut.TargetPath = executablePath;
                        shortcut.WorkingDirectory = GetAppDirectory(definition.AppName);
                        shortcut.IconLocation = executablePath;
                        shortcut.Save();
                    }
                    finally
                    {
                        System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
                    }
                }
                finally
                {
                    System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
                }

                // Keep the elevated-app behaviour that install sets up; a toggled
                // shortcut used to lose the RunAsUser flag.
                if (definition.RequiresElevation)
                {
                    SetShortcutRunAsAdmin(GetDesktopShortcutPath(definition.AppName));
                }

                return true;
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "[PortableApp] Failed to create desktop shortcut for {AppName}", definition.AppName);
                return false;
            }
        }

        private static string GetDesktopShortcutPath(string appName) =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                $"{appName}.lnk");

        private static bool TryDeleteDesktopShortcut(string appName)
        {
            try
            {
                string shortcutPath = GetDesktopShortcutPath(appName);
                if (File.Exists(shortcutPath))
                {
                    File.Delete(shortcutPath);
                }

                return true;
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "[PortableApp] Failed to remove desktop shortcut for {AppName}", appName);
                return false;
            }
        }

        /// <summary>
        /// Launches a portable app, optionally elevated.
        /// </summary>
        public Task<bool> LaunchAsync(
            PortableAppDefinition definition,
            bool runElevated = false,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(definition);

            string appDirectory = GetAppDirectory(definition.AppName);
            string executablePath = GetExecutablePath(definition);

            if (!File.Exists(executablePath))
            {
                return Task.FromResult(false);
            }

            try
            {
                ProcessStartInfo startInfo = new(executablePath)
                {
                    UseShellExecute = true,
                    WorkingDirectory = appDirectory
                };

                if (runElevated)
                {
                    startInfo.Verb = "runas";
                }

                Process.Start(startInfo);
                return Task.FromResult(true);
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "[PortableApp] Failed to launch {AppName}", definition.AppName);
                return Task.FromResult(false);
            }
        }

        /// <summary>
        /// Gets the full path to a portable app's executable.
        /// </summary>
        public string GetExecutablePath(PortableAppDefinition definition)
        {
            ArgumentNullException.ThrowIfNull(definition);
            return Path.Combine(GetAppDirectory(definition.AppName), definition.ExecutableName);
        }

        private static GitHubAsset? FindReleaseAsset(GitHubRelease release, PortableAppDefinition definition)
        {
            if (release.Assets is null)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(definition.AssetNamePattern))
            {
                return release.Assets.FirstOrDefault(asset =>
                    !string.IsNullOrWhiteSpace(asset.Name) &&
                    Regex.IsMatch(asset.Name, definition.AssetNamePattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
            }

            return release.Assets.FirstOrDefault(asset =>
                asset.Name?.Equals(definition.AssetName, StringComparison.OrdinalIgnoreCase) == true);
        }

        private static bool IsArchiveAsset(string assetName)
        {
            string extension = Path.GetExtension(assetName);
            return extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".7z", StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<PortableAppInstallResult?> ExtractArchiveToAppDirectoryAsync(
            string archivePath,
            string assetName,
            string appDirectory,
            string executableName,
            CancellationToken cancellationToken)
        {
            string extractDirectory = Path.Combine(Path.GetTempPath(), "SynToolkit", "PortableExtract", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(extractDirectory);

            try
            {
                string extension = Path.GetExtension(assetName);
                if (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    ZipFile.ExtractToDirectory(archivePath, extractDirectory, overwriteFiles: true);
                }
                else
                {
                    string? sevenZipPath = FindSevenZipExecutable();
                    if (sevenZipPath is null)
                    {
                        return new PortableAppInstallResult(
                            false,
                            "7-Zip is required to extract this download. Install 7-Zip from the catalog and try again.");
                    }

                    int exitCode = await RunProcessAsync(
                        sevenZipPath,
                        $"x -y -o\"{extractDirectory}\" \"{archivePath}\"",
                        cancellationToken);
                    if (exitCode != 0)
                    {
                        return new PortableAppInstallResult(false, $"7-Zip extraction failed with exit code {exitCode}.");
                    }
                }

                string? extractedExecutable = FindExtractedExecutable(extractDirectory, executableName);
                if (extractedExecutable is null)
                {
                    return new PortableAppInstallResult(
                        false,
                        $"The archive did not contain {executableName}.");
                }

                // Keep configs and companion files next to the executable.
                string sourceRoot = Path.GetDirectoryName(extractedExecutable) == extractDirectory
                    ? extractDirectory
                    : FindArchiveContentRoot(extractDirectory, extractedExecutable);

                CopyDirectory(sourceRoot, appDirectory);
                return null;
            }
            finally
            {
                TryDeleteDirectory(extractDirectory);
            }
        }

        private static string FindArchiveContentRoot(string extractDirectory, string executablePath)
        {
            string? current = Path.GetDirectoryName(executablePath);
            while (!string.IsNullOrWhiteSpace(current) &&
                   !current.Equals(extractDirectory, StringComparison.OrdinalIgnoreCase))
            {
                string? parent = Path.GetDirectoryName(current);
                if (parent is null || parent.Equals(extractDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    return current;
                }

                current = parent;
            }

            return extractDirectory;
        }

        private static string? FindExtractedExecutable(string extractDirectory, string executableName)
        {
            string directPath = Path.Combine(extractDirectory, executableName);
            if (File.Exists(directPath))
            {
                return directPath;
            }

            return Directory.EnumerateFiles(extractDirectory, executableName, SearchOption.AllDirectories)
                .FirstOrDefault();
        }

        private static string? FindSevenZipExecutable()
        {
            string[] candidates =
            [
                Path.Combine(AppContext.BaseDirectory, "assets", "7-Zip", "7z.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "7-Zip", "7z.exe")
            ];

            return candidates.FirstOrDefault(File.Exists);
        }

        private static async Task<int> RunProcessAsync(
            string fileName,
            string arguments,
            CancellationToken cancellationToken)
        {
            ProcessStartInfo startInfo = new()
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"{Path.GetFileName(fileName)} could not be started.");
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode;
        }

        private static void CopyDirectory(string sourceDirectory, string destinationDirectory)
        {
            Directory.CreateDirectory(destinationDirectory);
            foreach (string directory in Directory.EnumerateDirectories(sourceDirectory, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(sourceDirectory, directory);
                Directory.CreateDirectory(Path.Combine(destinationDirectory, relative));
            }

            foreach (string file in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(sourceDirectory, file);
                string destination = Path.Combine(destinationDirectory, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, overwrite: true);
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
            catch
            {
                // Best-effort cleanup of the extraction scratch folder.
            }
        }

        private static string GetAppDirectory(string appName) =>
            Path.Combine(PortableAppsRoot, appName);

        private static string GetStartMenuShortcutPath(string appName) =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                $"{appName}.lnk");

        /// <summary>
        /// Creates a Windows shortcut (.lnk) file using WScript.Shell COM.
        /// Returns (success, errorMessage).
        /// </summary>
        private static (bool Success, string? Error) TryCreateShortcut(
            string shortcutPath,
            string targetPath,
            string workingDirectory,
            string appName,
            bool requiresElevation)
        {
            try
            {
                // Ensure parent directory exists (for Start Menu)
                string? parentDir = Path.GetDirectoryName(shortcutPath);
                if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }

                // Use WScript.Shell COM to create the shortcut
                Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType is null)
                {
                    return (false, "WScript.Shell COM is unavailable");
                }

                object? shell = Activator.CreateInstance(shellType);
                if (shell is null)
                {
                    return (false, "Failed to create WScript.Shell instance");
                }

                try
                {
                    object? shortcut = shellType.InvokeMember(
                        "CreateShortcut",
                        BindingFlags.InvokeMethod,
                        null,
                        shell,
                        [shortcutPath]);

                    if (shortcut is null)
                    {
                        return (false, "Failed to create shortcut object");
                    }

                    try
                    {
                        Type shortcutType = shortcut.GetType();

                        // Set TargetPath
                        shortcutType.InvokeMember(
                            "TargetPath",
                            BindingFlags.SetProperty,
                            null,
                            shortcut,
                            [targetPath]);

                        // Set WorkingDirectory
                        shortcutType.InvokeMember(
                            "WorkingDirectory",
                            BindingFlags.SetProperty,
                            null,
                            shortcut,
                            [workingDirectory]);

                        // Set IconLocation (use the exe itself)
                        shortcutType.InvokeMember(
                            "IconLocation",
                            BindingFlags.SetProperty,
                            null,
                            shortcut,
                            [$"{targetPath},0"]);

                        // Set Description
                        shortcutType.InvokeMember(
                            "Description",
                            BindingFlags.SetProperty,
                            null,
                            shortcut,
                            [$"Launch {appName} (installed by SynToolkit)"]);

                        // Save the shortcut
                        shortcutType.InvokeMember(
                            "Save",
                            BindingFlags.InvokeMethod,
                            null,
                            shortcut,
                            null);
                    }
                    finally
                    {
                        Marshal.FinalReleaseComObject(shortcut);
                    }

                    // If elevation is required, set the "Run as administrator" flag
                    // This is done by modifying the .lnk file header directly
                    if (requiresElevation && File.Exists(shortcutPath))
                    {
                        SetShortcutRunAsAdmin(shortcutPath);
                    }

                    App.logger.Info("[PortableApp] Created shortcut: {ShortcutPath}", shortcutPath);
                    return (true, null);
                }
                finally
                {
                    if (shell is IDisposable disposable)
                    {
                        disposable.Dispose();
                    }
                    else if (shell != null)
                    {
                        Marshal.FinalReleaseComObject(shell);
                    }
                }
            }
            catch (Exception exception)
            {
                App.logger.Error(exception, "[PortableApp] Failed to create shortcut: {ShortcutPath}", shortcutPath);
                return (false, exception.Message);
            }
        }

        /// <summary>
        /// Sets the "Run as administrator" flag in a .lnk file by modifying the header.
        /// The flag is at byte offset 0x15, bit 0x20 (SLDF_RUNAS_USER).
        /// </summary>
        private static void SetShortcutRunAsAdmin(string shortcutPath)
        {
            try
            {
                // Read the .lnk file
                byte[] data = File.ReadAllBytes(shortcutPath);

                // The .lnk header is at least 0x4C bytes
                // The LinkFlags field is at offset 0x14 (DWORD)
                // But the "Run as administrator" flag is actually in the
                // ShellLinkDataFlags at offset 0x15
                // Specifically, we need to set the SLDF_RUNAS_USER flag (0x2000)
                // which is in the LinkInfo flags at byte 0x15

                // Actually, the standard way is to modify byte at offset 0x15
                // and set bit 5 (0x20) which represents the "Run as different user" legacy flag
                // However, the proper "Run as administrator" is done via IShellLinkDataList

                // Simpler approach: modify the flag byte directly
                // At offset 0x15, set the high bit of the flags
                if (data.Length > 0x15)
                {
                    data[0x15] |= 0x20; // Set run as admin flag
                    File.WriteAllBytes(shortcutPath, data);
                    App.logger.Debug("[PortableApp] Set run-as-admin flag for shortcut: {ShortcutPath}", shortcutPath);
                }
            }
            catch (Exception exception)
            {
                // Non-fatal - shortcut still works, just won't auto-elevate
                App.logger.Debug(exception, "[PortableApp] Could not set run-as-admin flag for shortcut: {ShortcutPath}", shortcutPath);
            }
        }

        private static async Task<PortableAppMetadata?> ReadInstallMetadataAsync(
            string appName,
            CancellationToken cancellationToken)
        {
            string appDirectory = GetAppDirectory(appName);
            string metadataPath = Path.Combine(appDirectory, "install.json");

            if (!File.Exists(metadataPath))
            {
                return null;
            }

            try
            {
                string json = await File.ReadAllTextAsync(metadataPath, cancellationToken);
                return JsonSerializer.Deserialize<PortableAppMetadata>(json, JsonOptions);
            }
            catch (Exception exception)
            {
                App.logger.Debug(exception, "[PortableApp] Failed to read metadata for {AppName}", appName);
                return null;
            }
        }

        private async Task<GitHubRelease> GetLatestReleaseAsync(
            string owner,
            string repo,
            CancellationToken cancellationToken)
        {
            string url = $"https://api.github.com/repos/{owner}/{repo}/releases/latest";
            HttpResponseMessage response = await GitHubClient.GetAsync(url, cancellationToken);
            response.EnsureSuccessStatusCode();

            GitHubRelease? release = await response.Content.ReadFromJsonAsync<GitHubRelease>(JsonOptions, cancellationToken);
            return release ?? throw new InvalidOperationException("Failed to parse GitHub release response.");
        }

        private static async Task DownloadFileAsync(
            string url,
            string targetPath,
            IProgress<double>? progress,
            CancellationToken cancellationToken)
        {
            using HttpResponseMessage response = await GitHubClient.GetAsync(
                url,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();

            long? totalBytes = response.Content.Headers.ContentLength;
            await using Stream contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using FileStream fileStream = new(targetPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

            byte[] buffer = new byte[81920];
            long totalBytesRead = 0;
            int bytesRead;

            while ((bytesRead = await contentStream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                totalBytesRead += bytesRead;

                if (totalBytes > 0)
                {
                    // Scale progress between 0.1 and 0.8 (download phase)
                    double downloadProgress = 0.1 + (0.7 * totalBytesRead / totalBytes.Value);
                    progress?.Report(downloadProgress);
                }
            }
        }

        private static async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
        {
            await using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        private static async Task<string?> TryReadSha256FromSumsFileAsync(
            string sumsPath,
            string assetName,
            CancellationToken cancellationToken)
        {
            string[] lines = await File.ReadAllLinesAsync(sumsPath, cancellationToken);
            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
                {
                    continue;
                }

                // Formats: "<hash>  <file>" or "<hash> *<file>"
                Match match = Regex.Match(
                    line.Trim(),
                    @"^(?<hash>[A-Fa-f0-9]{64})\s+\*?(?<name>.+)$",
                    RegexOptions.CultureInvariant);
                if (!match.Success)
                {
                    continue;
                }

                string name = match.Groups["name"].Value.Trim().Trim('"');
                if (name.Equals(assetName, StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileName(name).Equals(assetName, StringComparison.OrdinalIgnoreCase))
                {
                    return match.Groups["hash"].Value.ToLowerInvariant();
                }
            }

            return null;
        }

        /// <summary>
        /// Waits for the installer and cannot be canceled: stopping halfway could leave a broken
        /// app, and giving up on the wait would report "canceled" while the installer still runs.
        /// </summary>
        private static async Task<int> RunElevatedSetupAsync(string setupPath, string silentArguments)
        {
            ProcessStartInfo startInfo = new()
            {
                FileName = setupPath,
                Arguments = silentArguments,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            try
            {
                using Process process = Process.Start(startInfo)
                    ?? throw new InvalidOperationException("The installer process could not be started.");
                using CancellationTokenSource timeout = new(SetupTimeout);
                try
                {
                    await process.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    throw new TimeoutException(
                        $"The installer is still running after {SetupTimeout.TotalMinutes:0} minutes. Check it in Task Manager.");
                }

                return process.ExitCode;
            }
            catch (System.ComponentModel.Win32Exception exception) when (exception.NativeErrorCode == 1223)
            {
                // User cancelled the UAC prompt.
                return 1223;
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Best-effort cleanup after a failed verification.
            }
        }

        private static async Task SaveInstallMetadataAsync(
            string appName,
            string version,
            string downloadUrl,
            bool desktopShortcutCreated,
            bool startMenuShortcutCreated,
            bool userDeletedDesktopShortcut,
            bool userDeletedStartMenuShortcut,
            CancellationToken cancellationToken)
        {
            string appDirectory = GetAppDirectory(appName);
            string metadataPath = Path.Combine(appDirectory, "install.json");

            PortableAppMetadata metadata = new()
            {
                Version = version,
                InstalledAt = DateTime.UtcNow,
                DownloadUrl = downloadUrl,
                DesktopShortcutCreated = desktopShortcutCreated,
                StartMenuShortcutCreated = startMenuShortcutCreated,
                UserDeletedDesktopShortcut = userDeletedDesktopShortcut,
                UserDeletedStartMenuShortcut = userDeletedStartMenuShortcut
            };

            string json = JsonSerializer.Serialize(metadata, JsonOptions);
            await File.WriteAllTextAsync(metadataPath, json, cancellationToken);
        }

        private static HttpClient CreateGitHubClient()
        {
            HttpClient client = new();
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SynToolkit/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }

        // GitHub API response models
        private sealed class GitHubRelease
        {
            [JsonPropertyName("tag_name")]
            public string? TagName { get; set; }

            [JsonPropertyName("name")]
            public string? Name { get; set; }

            [JsonPropertyName("assets")]
            public List<GitHubAsset>? Assets { get; set; }
        }

        private sealed class GitHubAsset
        {
            [JsonPropertyName("name")]
            public string? Name { get; set; }

            [JsonPropertyName("browser_download_url")]
            public string? BrowserDownloadUrl { get; set; }

            [JsonPropertyName("size")]
            public long Size { get; set; }

            [JsonPropertyName("digest")]
            public string? Digest { get; set; }
        }

        private sealed class PortableAppMetadata
        {
            public string? Version { get; set; }
            public DateTime InstalledAt { get; set; }
            public string? DownloadUrl { get; set; }
            public bool DesktopShortcutCreated { get; set; }
            public bool StartMenuShortcutCreated { get; set; }
            public bool UserDeletedDesktopShortcut { get; set; }
            public bool UserDeletedStartMenuShortcut { get; set; }
        }
    }

    /// <summary>
    /// Definition for a portable app from GitHub releases.
    /// </summary>
    public sealed record PortableAppDefinition(
        string AppName,
        string GitHubOwner,
        string GitHubRepo,
        string AssetName,
        string ExecutableName,
        string? ExpectedSha256 = null,
        bool RequiresElevation = false,
        bool CreateDesktopShortcut = true,
        string? AssetNamePattern = null);

    /// <summary>
    /// Definition for a machine-wide setup downloaded from GitHub releases.
    /// </summary>
    public sealed record GitHubSetupDefinition(
        string AppName,
        string GitHubOwner,
        string GitHubRepo,
        string AssetNamePattern,
        string SilentArguments = "/S",
        string Sha256SumsAssetName = "SHA256SUMS.txt",
        int MinimumWindowsBuild = 19045,
        bool RequireX64 = true);

    /// <summary>
    /// Result of a portable app install/uninstall operation.
    /// </summary>
    public sealed record PortableAppInstallResult(
        bool Succeeded,
        string Message,
        string? InstalledVersion = null,
        string? InstallPath = null,
        bool DesktopShortcutCreated = false,
        bool StartMenuShortcutCreated = false,
        string? ShortcutError = null);

    /// <summary>
    /// Status of an installed portable app.
    /// </summary>
    public sealed record PortableAppStatus(
        bool IsInstalled,
        string? InstalledVersion,
        string? AvailableVersion,
        bool IsUpdateAvailable);
}
