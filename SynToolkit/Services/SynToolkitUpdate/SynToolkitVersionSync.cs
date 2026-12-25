#nullable enable

using SynToolkit.Services.SynergyOsUpdate;

namespace SynToolkit.Services.SynToolkitUpdate
{
    /// <summary>
    /// Lets pre-reset 1.1–1.9 installs move to the synced 1.0 series.
    /// 1.0 is numerically older than 1.9, so a normal "is newer" check would
    /// hide that release and leave those PCs behind.
    /// </summary>
    public static class SynToolkitVersionSync
    {
        public static bool IsUpdateAvailable(string? latest, string? installed)
        {
            if (SynergyOsSemVer.IsNewer(latest, installed))
            {
                return true;
            }

            return IsResetDowngrade(latest, installed);
        }

        public static bool IsResetDowngrade(string? latest, string? installed)
        {
            return IsPreResetVersion(installed) && IsSyncedSeriesStart(latest);
        }

        public static bool IsPreResetVersion(string? version)
        {
            if (!SynergyOsSemVer.TryParse(version, out SynergyOsSemVer.ParsedVersion? parsed) ||
                parsed is null ||
                parsed.Segments.Length == 0)
            {
                return false;
            }

            int major = parsed.Segments[0];
            int minor = parsed.Segments.Length > 1 ? parsed.Segments[1] : 0;
            return major == 1 && minor is >= 1 and <= 9;
        }

        public static bool IsSyncedSeriesStart(string? version)
        {
            if (!SynergyOsSemVer.TryParse(version, out SynergyOsSemVer.ParsedVersion? parsed) ||
                parsed is null ||
                parsed.Segments.Length == 0)
            {
                return false;
            }

            int major = parsed.Segments[0];
            int minor = parsed.Segments.Length > 1 ? parsed.Segments[1] : 0;
            return major == 1 && minor == 0;
        }
    }
}
