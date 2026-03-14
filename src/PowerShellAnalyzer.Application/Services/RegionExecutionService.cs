using System.Text;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class RegionExecutionService : IRegionExecutionService
{
    public IReadOnlyList<RegionMatch> GetRegions(string scriptText)
    {
        ArgumentNullException.ThrowIfNull(scriptText);

        var matches = new List<RegionMatch>();
        var lines = NormalizeLines(scriptText);
        var stack = new Stack<(int HotkeyNumber, int StartLine)>();

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index].Trim();
            if (line.StartsWith("#region", StringComparison.OrdinalIgnoreCase))
            {
                for (var hotkey = 1; hotkey <= 9; hotkey++)
                {
                    if (line.Contains($"@{hotkey}", StringComparison.Ordinal))
                    {
                        stack.Push((hotkey, index));
                        break;
                    }
                }
            }
            else if (line.StartsWith("#endregion", StringComparison.OrdinalIgnoreCase) && stack.Count > 0)
            {
                var current = stack.Pop();
                matches.Add(new RegionMatch(
                    current.HotkeyNumber,
                    current.StartLine + 1,
                    index + 1,
                    JoinLines(lines, current.StartLine, index)));
            }
        }

        return matches
            .OrderBy(match => match.HotkeyNumber)
            .ThenBy(match => match.StartLine)
            .ToArray();
    }

    public RegionMatch? TryGetRegion(string scriptText, int hotkeyNumber)
    {
        if (hotkeyNumber is < 1 or > 9)
        {
            return null;
        }

        return GetRegions(scriptText).FirstOrDefault(region => region.HotkeyNumber == hotkeyNumber);
    }

    private static List<string> NormalizeLines(string scriptText) =>
        scriptText.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n')
            .ToList();

    private static string JoinLines(IReadOnlyList<string> lines, int startLine, int endLine)
    {
        var builder = new StringBuilder();

        for (var index = startLine; index <= endLine; index++)
        {
            builder.AppendLine(lines[index]);
        }

        return builder.ToString();
    }
}
