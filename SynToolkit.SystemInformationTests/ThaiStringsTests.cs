using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SynToolkit.SystemInformationTests;

internal static class ThaiStringsTests
{
    public static void MatchEnglish()
    {
        Dictionary<string, string> english = Load("en_us.json");
        Dictionary<string, string> thai = Load("th_th.json");

        List<string> problems = english
            .Where(pair => !thai.TryGetValue(pair.Key, out string? text) || Placeholders(text) != Placeholders(pair.Value))
            .Select(pair => pair.Key)
            .ToList();

        if (problems.Count > 0)
        {
            throw new InvalidOperationException("Missing or mismatched Thai strings: " + string.Join(", ", problems));
        }
    }

    /// <summary>
    /// Machine translation once returned the same text hundreds of times, which pushed a page off
    /// screen. Placeholders that English does not have would make string.Format throw.
    /// </summary>
    public static void EveryLanguageIsUsable()
    {
        Dictionary<string, string> english = Load("en_us.json");
        List<string> problems = new();

        foreach (string path in Directory.GetFiles(LanguageDirectory(), "*_*.json"))
        {
            string fileName = Path.GetFileName(path);
            foreach ((string key, string text) in Load(fileName))
            {
                if (!english.TryGetValue(key, out string? source))
                {
                    continue;
                }

                if (IsRepeated(text) && !IsRepeated(source))
                {
                    problems.Add($"{fileName} {key}: repeated text");
                }

                if (Regex.Matches(text, @"\{\d+\}").Any(match => !source.Contains(match.Value, StringComparison.Ordinal)))
                {
                    problems.Add($"{fileName} {key}: unknown placeholder");
                }
            }
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException(string.Join("; ", problems));
        }
    }

    // One fragment many times over, or a whole word three times in a row.
    private static bool IsRepeated(string text) =>
        Regex.IsMatch(text, @"(\S.{0,20}?)\1{7,}") || Regex.IsMatch(text, @"\b(\w{2,})(\s+\1\b){2,}");

    private static string Placeholders(string text) =>
        string.Join(',', Regex.Matches(text, @"\{\d+\}").Select(match => match.Value).Distinct().Order());

    private static Dictionary<string, string> Load(string fileName) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(LanguageDirectory(), fileName)))!;

    private static string LanguageDirectory([CallerFilePath] string sourcePath = "") =>
        Path.Combine(Path.GetDirectoryName(sourcePath)!, "..", "SynToolkit", "lang");
}
