using IOPath = System.IO.Path;

namespace PowerShellAnalyzer.Application.Models;

public sealed class WorkspaceDiagnosticTarget
{
    private static readonly StringComparison Paths = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private WorkspaceDiagnosticTarget(string relativePath, string path, bool isFolder) =>
        (RelativePath, Path, IsFolder) = (relativePath, path, isFolder);

    public string RelativePath { get; }
    public string Path { get; }
    public bool IsFolder { get; }

    public static WorkspaceDiagnosticTarget? Create(string root, string path, bool isFolder)
    {
        if (!IOPath.IsPathFullyQualified(root) || !IOPath.IsPathFullyQualified(path)) return null;
        var fullRoot = IOPath.TrimEndingDirectorySeparator(IOPath.GetFullPath(root));
        var fullPath = IOPath.TrimEndingDirectorySeparator(IOPath.GetFullPath(path));
        return IsBelow(fullRoot, fullPath) ? new(IOPath.GetRelativePath(fullRoot, fullPath), fullPath, isFolder) : null;
    }

    public bool Contains(string? path) => path is not null && (IsFolder ? IsBelow(Path, path) : string.Equals(Path, path, Paths));

    internal bool ShouldVisit(string path, bool isFolder) =>
        isFolder ? IsBelow(path, Path) || string.Equals(Path, path, Paths) || Contains(path) : Contains(path);

    private static bool IsBelow(string folder, string path) => path.Length > folder.Length && path.StartsWith(folder, Paths) &&
        (IOPath.EndsInDirectorySeparator(folder) || path[folder.Length] == IOPath.DirectorySeparatorChar ||
            path[folder.Length] == IOPath.AltDirectorySeparatorChar);
}

public sealed record WorkspaceDiagnosticReport(WorkspaceSource Source, ScriptParseResult Parse);

public sealed record WorkspaceDiagnosticScan(IReadOnlyList<WorkspaceDiagnosticReport> Reports, int ParsedSources,
    int SkippedByParser, int UnreadableSources, bool LimitReached)
{
    public int SyntaxOnlySources { get; init; }
    public string? AnalyzerStatus { get; init; }
}
