namespace PowerShellAnalyzer.Application.Models;

public sealed record WorkspaceFileEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    bool HasChildren)
{
    public bool HiddenAttribute { get; init; }
}
