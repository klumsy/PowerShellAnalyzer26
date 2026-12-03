namespace PowerShellAnalyzer.Application.Models;

public sealed record WorkspaceExplorerState(IReadOnlyList<string> Expanded, string? Selected, bool SelectedIsDirectory)
{
    public const int MaximumExpanded = 48;
    public const int MaximumCharacters = 8192;
    public const int MaximumRouteLength = 512;

    public bool IsUsable() => Expanded is { Count: <= MaximumExpanded } && Expanded.All(IsRoute) &&
        Expanded.Distinct(StringComparer.Ordinal).Count() == Expanded.Count &&
        (Selected is null || IsRoute(Selected)) && Expanded.Sum(path => path.Length) + (Selected?.Length ?? 0) <= MaximumCharacters;

    public static bool IsRoute(string? path) => path is { Length: > 0 and <= MaximumRouteLength } &&
        !path.Any(char.IsControl) && !path.Contains('\\') && !path.Contains(':') &&
        path.Split('/') is { Length: <= 16 } parts && parts.All(part => part is not ("" or "." or ".."));
}
