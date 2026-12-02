namespace PowerShellAnalyzer.PowerShell;

internal static class WorkspaceRelativePath
{
    internal static bool IsExplicit(string path) => path.Length > 2 && path[0] == '.' &&
        (path[1] is '/' or '\\' || path.Length > 3 && path[1] == '.' && path[2] is '/' or '\\');

    internal static bool MightAppear(string source) => source.Contains("./", StringComparison.Ordinal) || source.Contains(".\\", StringComparison.Ordinal);

    internal static string? Resolve(string workspace, string? currentDirectory, string literal, CancellationToken token)
    {
        if (currentDirectory is null || !IsExplicit(literal) || literal.Length > 4096 ||
            literal.AsSpan().IndexOfAny(":*?[]") >= 0 || literal.Any(char.IsControl) ||
            !IsWorkspaceLocation(workspace, currentDirectory) || DiskSiblingSource.ReadDirectoryStamp(currentDirectory, token) is null)
            return null;

        var directory = currentDirectory;
        var relative = literal.Replace('\\', '/');
        if (relative.StartsWith("./", StringComparison.Ordinal)) relative = relative[2..];
        while (relative.StartsWith("../", StringComparison.Ordinal))
        {
            if (Path.GetDirectoryName(directory) is not { } parent || !IsWorkspaceLocation(workspace, parent)) return null;
            directory = parent;
            relative = relative[3..];
        }

        // Never normalize away an internal 'directory/..'; the discarded directory may be a link.
        if (relative.Split('/').Any(part => part is "" or "." or "..")) return null;
        return DiskSiblingSource.NormalizeLocalPath(Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar))) is { } path &&
            WorkspaceModuleExports.IsInside(workspace, path) ? path : null;
    }

    private static bool IsWorkspaceLocation(string workspace, string directory) =>
        string.Equals(workspace, directory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
        WorkspaceModuleExports.IsInside(workspace, directory);
}
