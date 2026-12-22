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

    private static string Placeholders(string text) =>
        string.Join(',', Regex.Matches(text, @"\{\d+\}").Select(match => match.Value).Distinct().Order());

    private static Dictionary<string, string> Load(string fileName, [CallerFilePath] string sourcePath = "")
    {
        string path = Path.Combine(Path.GetDirectoryName(sourcePath)!, "..", "SynToolkit", "lang", fileName);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
    }
}
