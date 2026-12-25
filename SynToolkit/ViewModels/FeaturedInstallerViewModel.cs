#nullable enable

using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using SynToolkit.Services;

namespace SynToolkit.ViewModels
{
    public enum InstallerAvailabilityState
    {
        Checking,
        NotInstalled,
        Installed,
        UpdateAvailable,
        ManualSetup,
        Unavailable
    }

    /// <summary>
    /// A selectable app in the curated installer catalog.
    /// </summary>
    public partial class FeaturedInstallerViewModel : ObservableObject
    {
        public FeaturedInstallerViewModel(
            string name,
            string category,
            string description,
            string iconSource,
            string downloadUrl,
            string packageIdentifier,
            IReadOnlyList<string> installedDisplayNamePrefixes,
            bool isEssential = false,
            string? silentArgumentsOverride = null,
            bool isManualOnly = false,
            string packageSource = "winget",
            IReadOnlyList<string>? categories = null)
        {
            Name = name;
            Category = category;
            // Extra categories let an app appear under more than one filter without
            // duplicating the catalog entry (e.g. Utility + Rust Made Alternatives).
            Categories = NormalizeCategories(category, categories);
            Description = description;
            IconSource = iconSource;
            DownloadUri = new Uri(downloadUrl);
            PackageIdentifier = packageIdentifier;
            InstalledDisplayNamePrefixes = installedDisplayNamePrefixes;
            IsEssential = isEssential;
            SilentArgumentsOverride = silentArgumentsOverride;
            IsManualOnly = isManualOnly;
            PackageSource = packageSource;
            IsPortableApp = false;
            IsGitHubSetupApp = false;
            PortableAppDefinition = null;
            GitHubSetupDefinition = null;
            UnavailableReason = null;
            _availabilityState = isManualOnly
                ? InstallerAvailabilityState.ManualSetup
                : InstallerAvailabilityState.Checking;
        }

        /// <summary>
        /// Creates a portable app entry that downloads from GitHub releases.
        /// </summary>
        public static FeaturedInstallerViewModel CreatePortableApp(
            string name,
            string category,
            string description,
            string iconSource,
            string gitHubOwner,
            string gitHubRepo,
            string assetName,
            string executableName,
            bool isEssential = false,
            bool requiresElevation = false,
            string? expectedSha256 = null,
            string? warningMessage = null,
            bool createDesktopShortcut = true,
            string? assetNamePattern = null)
        {
            PortableAppDefinition definition = new(
                name,
                gitHubOwner,
                gitHubRepo,
                assetName,
                executableName,
                expectedSha256,
                requiresElevation,
                createDesktopShortcut,
                assetNamePattern);

            return new FeaturedInstallerViewModel(
                name,
                category,
                description,
                iconSource,
                $"https://github.com/{gitHubOwner}/{gitHubRepo}/releases",
                $"portable.{gitHubOwner}.{gitHubRepo}",
                Array.Empty<string>(),
                isEssential,
                null,
                false,
                "portable")
            {
                IsPortableApp = true,
                PortableAppDefinition = definition,
                WarningMessage = warningMessage
            };
        }

        /// <summary>
        /// Creates a GitHub release setup entry that downloads a machine-wide installer
        /// (for example NSIS), verifies SHA256SUMS.txt, and runs it silently.
        /// </summary>
        public static FeaturedInstallerViewModel CreateGitHubSetupApp(
            string name,
            string category,
            string description,
            string iconSource,
            string gitHubOwner,
            string gitHubRepo,
            string assetNamePattern,
            IReadOnlyList<string> installedDisplayNamePrefixes,
            string silentArguments = "/S",
            string homepageUrl = "",
            bool isEssential = false,
            string? warningMessage = null,
            IReadOnlyList<string>? categories = null,
            int minimumWindowsBuild = 19045,
            bool requireX64 = true)
        {
            GitHubSetupDefinition definition = new(
                name,
                gitHubOwner,
                gitHubRepo,
                assetNamePattern,
                silentArguments,
                "SHA256SUMS.txt",
                minimumWindowsBuild,
                requireX64);

            string releasesUrl = $"https://github.com/{gitHubOwner}/{gitHubRepo}/releases";
            return new FeaturedInstallerViewModel(
                name,
                category,
                description,
                iconSource,
                string.IsNullOrWhiteSpace(homepageUrl) ? releasesUrl : homepageUrl,
                $"github-setup.{gitHubOwner}.{gitHubRepo}",
                installedDisplayNamePrefixes,
                isEssential,
                silentArguments,
                false,
                "github-setup",
                categories)
            {
                IsGitHubSetupApp = true,
                GitHubSetupDefinition = definition,
                WarningMessage = warningMessage
            };
        }

        private static IReadOnlyList<string> NormalizeCategories(
            string primaryCategory,
            IReadOnlyList<string>? extraCategories)
        {
            List<string> categories = new() { primaryCategory };
            if (extraCategories != null)
            {
                foreach (string category in extraCategories)
                {
                    if (!string.IsNullOrWhiteSpace(category) &&
                        !categories.Exists(existing =>
                            existing.Equals(category, StringComparison.OrdinalIgnoreCase)))
                    {
                        categories.Add(category);
                    }
                }
            }

            return categories;
        }

        public string Name { get; }

        public string Category { get; }

        /// <summary>
        /// All filter categories this app belongs to. Always includes <see cref="Category"/>.
        /// </summary>
        public IReadOnlyList<string> Categories { get; }

        public string Description { get; }

        public string IconSource { get; }

        public Uri DownloadUri { get; }

        public string PackageIdentifier { get; }

        public IReadOnlyList<string> InstalledDisplayNamePrefixes { get; }

        public bool IsEssential { get; }

        public string? SilentArgumentsOverride { get; }

        public bool IsManualOnly { get; }

        public string PackageSource { get; }

        /// <summary>
        /// Whether this is a portable app downloaded from GitHub releases.
        /// </summary>
        public bool IsPortableApp { get; private init; }

        /// <summary>
        /// Whether this downloads a machine-wide GitHub setup installer (NSIS/Inno/etc.).
        /// </summary>
        public bool IsGitHubSetupApp { get; private init; }

        /// <summary>
        /// Definition for portable app downloads. Only set when IsPortableApp is true.
        /// </summary>
        public PortableAppDefinition? PortableAppDefinition { get; private init; }

        /// <summary>
        /// Definition for GitHub setup installs. Only set when IsGitHubSetupApp is true.
        /// </summary>
        public GitHubSetupDefinition? GitHubSetupDefinition { get; private init; }

        /// <summary>
        /// Warning message to display for this app (e.g., unsigned executable warning).
        /// </summary>
        public string? WarningMessage { get; init; }

        /// <summary>
        /// Why the app is unavailable on this PC, when <see cref="AvailabilityState"/> is Unavailable.
        /// </summary>
        public string? UnavailableReason { get; private set; }

        public string PublisherLinkText => IsManualOnly
            ? "Open official setup"
            : IsPortableApp || IsGitHubSetupApp
                ? "GitHub releases"
                : "Website";

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(QueueSelectionText))]
        public partial bool IsSelected { get; set; }

        private InstallerAvailabilityState _availabilityState = InstallerAvailabilityState.Checking;
        private string? _installedVersion;
        private string? _availableVersion;
        private bool _isUpdateCheckComplete = true;

        public InstallerAvailabilityState AvailabilityState
        {
            get => _availabilityState;
            private set
            {
                if (!SetProperty(ref _availabilityState, value))
                {
                    return;
                }

                if (!CanSelect)
                {
                    IsSelected = false;
                }

                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusDetail));
                OnPropertyChanged(nameof(StatusGlyph));
                OnPropertyChanged(nameof(IsCheckingStatus));
                OnPropertyChanged(nameof(CanSelect));
                OnPropertyChanged(nameof(CanUninstall));
                OnPropertyChanged(nameof(CanManageDesktopShortcut));
                OnPropertyChanged(nameof(IsUninstallButtonEnabled));
                OnPropertyChanged(nameof(PrimaryActionText));
            }
        }

        public string? InstalledVersion
        {
            get => _installedVersion;
            private set
            {
                if (SetProperty(ref _installedVersion, value))
                {
                    OnPropertyChanged(nameof(StatusDetail));
                }
            }
        }

        public string? AvailableVersion
        {
            get => _availableVersion;
            private set
            {
                if (SetProperty(ref _availableVersion, value))
                {
                    OnPropertyChanged(nameof(StatusDetail));
                }
            }
        }

        public string StatusText => AvailabilityState switch
        {
            InstallerAvailabilityState.Checking => "Checking...",
            InstallerAvailabilityState.NotInstalled => "Not installed",
            InstallerAvailabilityState.UpdateAvailable => "Update available",
            InstallerAvailabilityState.ManualSetup => "Manual setup",
            InstallerAvailabilityState.Unavailable => "Status unavailable",
            _ => "Installed"
        };

        public string StatusDetail => AvailabilityState switch
        {
            InstallerAvailabilityState.Checking => "Reading app status",
            InstallerAvailabilityState.NotInstalled => "Ready to install",
            InstallerAvailabilityState.ManualSetup => "Review the official instructions",
            InstallerAvailabilityState.UpdateAvailable when !string.IsNullOrWhiteSpace(InstalledVersion) &&
                !string.IsNullOrWhiteSpace(AvailableVersion) => $"{InstalledVersion} → {AvailableVersion}",
            InstallerAvailabilityState.Installed when !string.IsNullOrWhiteSpace(InstalledVersion) =>
                IsUpdateCheckComplete
                    ? $"Version {InstalledVersion}"
                    : $"Version {InstalledVersion} • update check unavailable",
            InstallerAvailabilityState.UpdateAvailable => "A newer version is ready",
            InstallerAvailabilityState.Unavailable =>
                string.IsNullOrWhiteSpace(UnavailableReason) ? "Refresh to try again" : UnavailableReason,
            _ => "Detected on this PC"
        };

        public string StatusGlyph => AvailabilityState switch
        {
            InstallerAvailabilityState.NotInstalled => "\uE896",
            InstallerAvailabilityState.UpdateAvailable => "\uE895",
            InstallerAvailabilityState.Installed => "\uE73E",
            InstallerAvailabilityState.ManualSetup => "\uE8A7",
            InstallerAvailabilityState.Unavailable => "\uE783",
            _ => string.Empty
        };

        public bool IsCheckingStatus => AvailabilityState == InstallerAvailabilityState.Checking;

        public bool IsUpdateCheckComplete
        {
            get => _isUpdateCheckComplete;
            private set
            {
                if (SetProperty(ref _isUpdateCheckComplete, value))
                {
                    OnPropertyChanged(nameof(StatusDetail));
                }
            }
        }

        public bool CanSelect => AvailabilityState is
            InstallerAvailabilityState.NotInstalled or InstallerAvailabilityState.UpdateAvailable;

        public bool CanUninstall => AvailabilityState is
            InstallerAvailabilityState.Installed or InstallerAvailabilityState.UpdateAvailable;

        public bool CanManageDesktopShortcut => IsPortableApp && CanUninstall;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DesktopShortcutActionText))]
        public partial bool HasDesktopShortcut { get; set; }

        public string DesktopShortcutActionText =>
            HasDesktopShortcut ? "Remove desktop shortcut" : "Desktop shortcut";

        private bool _isUninstalling;

        public bool IsUninstalling
        {
            get => _isUninstalling;
            set
            {
                if (SetProperty(ref _isUninstalling, value))
                {
                    OnPropertyChanged(nameof(IsUninstallButtonEnabled));
                    OnPropertyChanged(nameof(UninstallActionText));
                }
            }
        }

        public bool IsUninstallButtonEnabled => CanUninstall && !IsUninstalling;

        public string UninstallActionText => IsUninstalling ? "Uninstalling..." : "Uninstall";

        public string PrimaryActionText => AvailabilityState == InstallerAvailabilityState.UpdateAvailable
            ? "Update"
            : "Install";

        public string QueueSelectionText => IsSelected ? "Queued" : "Queue";

        public void ApplyAvailabilityState(
            InstallerAvailabilityState state,
            string? installedVersion = null,
            string? availableVersion = null,
            bool isUpdateCheckComplete = true,
            string? unavailableReason = null)
        {
            InstalledVersion = installedVersion;
            AvailableVersion = availableVersion;
            IsUpdateCheckComplete = isUpdateCheckComplete;
            UnavailableReason = state == InstallerAvailabilityState.Unavailable ? unavailableReason : null;
            OnPropertyChanged(nameof(UnavailableReason));
            AvailabilityState = state;
        }
    }
}
