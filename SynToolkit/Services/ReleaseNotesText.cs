#nullable enable

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace SynToolkit.Services
{
    /// <summary>
    /// Turns GitHub release Markdown into a short plain-text preview.
    /// </summary>
    public static class ReleaseNotesText
    {
        private const int DefaultMaxLength = 300;

        public static string Summarize(string? markdown, string? releaseName = null, int maxLength = DefaultMaxLength)
        {
            List<string> lines = new();
            int length = 0;

            foreach (string rawLine in (markdown ?? string.Empty).Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("```", StringComparison.Ordinal))
                {
                    continue;
                }

                line = CleanLine(line);

                // The card already shows the release name as its title.
                if (line.Length == 0 ||
                    (lines.Count == 0 && string.Equals(line, releaseName?.Trim(), StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (length + line.Length > maxLength)
                {
                    lines.Add(lines.Count == 0 ? line[..Math.Min(line.Length, maxLength)] + "\u2026" : "\u2026");
                    break;
                }

                lines.Add(line);
                length += line.Length + 1;
            }

            return string.Join('\n', lines);
        }

        private static string CleanLine(string line)
        {
            line = Regex.Replace(line, @"^#{1,6}\s+", string.Empty);
            line = Regex.Replace(line, @"^[-+*]\s+", "\u2022 ");
            line = Regex.Replace(line, @"!?\[([^\]]*)\]\([^)]*\)", "$1");
            line = Regex.Replace(line, @"\*\*|__|`", string.Empty);
            return line.Trim();
        }
    }
}
