namespace PowerShellAnalyzer.Application.Models;

public sealed record RunnableRegionPlan(
    int Start, int End, int FirstLine, int LastLine, string Indent, string Newline,
    bool EndsWithNewline, IReadOnlyList<int> UsedKeys)
{
    public static bool IsValidTitle(string title) =>
        title.Length <= 80 && !title.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029');

    public RunnableRegionEdit? CreateEdit(int key, string title)
    {
        if (key is < 1 or > 9 || UsedKeys.Contains(key) || !IsValidTitle(title)) return null;
        title = title.Trim();
        var opening = Indent + $"#region @{key}" + (title.Length == 0 ? "" : " " + title) + Newline;
        var closing = (EndsWithNewline ? "" : Newline) + Indent + "#endregion" + (EndsWithNewline ? Newline : "");
        return new(key, Start, End, opening, closing);
    }
}

public sealed record RunnableRegionEdit(int Key, int Start, int End, string Opening, string Closing);

public enum RunnableRegionStatus { Ready, InvalidSelection, UnsupportedSource, InvalidSyntax, NoFreeKeys }

public sealed record RunnableRegionAnalysis(RunnableRegionStatus Status, RunnableRegionPlan? Plan = null);
