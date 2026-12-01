namespace PowerShellAnalyzer.Application.Models;

public sealed record DebuggerWatchSetEntry(string Expression, bool Pinned);

public static class DebuggerWatchSet
{
    public const int MaxEntries = 32;

    public static DebuggerWatchSetEntry[] Missing(IReadOnlyList<DebuggerWatchSetEntry> entries, IEnumerable<string> existing)
    {
        var seen = new HashSet<string>(existing, StringComparer.Ordinal);
        return entries.Where(entry => seen.Add(entry.Expression)).ToArray();
    }
}
