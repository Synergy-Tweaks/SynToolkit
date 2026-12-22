using SynToolkit.Services;

namespace SynToolkit.SystemInformationTests;

internal static class ReleaseNotesTextTests
{
    public static void RunAll()
    {
        Equal(
            "\u2728 Changes\n\u2022 New Network Settings\n\u2022 Removed old settings",
            ReleaseNotesText.Summarize(
                "# SynergyOS v0.8\r\n## \u2728 Changes\r\n```diff\r\n+ New Network Settings\r\n- Removed old settings\r\n```",
                "SynergyOS v0.8"));
        Equal("See the guide, bold and code", ReleaseNotesText.Summarize("See [the guide](https://example.com), **bold** and `code`"));
        Equal("MY_long_name stays", ReleaseNotesText.Summarize("MY_long_name stays"));
        Equal(string.Empty, ReleaseNotesText.Summarize(null));
        Equal("aaaa\n\u2026", ReleaseNotesText.Summarize("aaaa\nbbbbbbbb", maxLength: 8));
        Equal("aaaaa\u2026", ReleaseNotesText.Summarize("aaaaaaaaaa", maxLength: 5));
    }

    private static void Equal(string expected, string actual)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Expected: {expected}, Actual: {actual}");
        }
    }
}
