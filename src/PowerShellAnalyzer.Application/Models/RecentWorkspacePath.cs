namespace PowerShellAnalyzer.Application.Models;

public sealed record RecentWorkspacePath(string Path, bool IsFolder)
{
    public const int FileLimit = 24;
    public const int FolderLimit = 12;
    public const int PathLimit = 4096;

    public static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > PathLimit || path.Any(char.IsControl) ||
            !System.IO.Path.IsPathFullyQualified(path)) return null;
        try
        {
            var full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
            return full.Length <= PathLimit ? full : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }
}
