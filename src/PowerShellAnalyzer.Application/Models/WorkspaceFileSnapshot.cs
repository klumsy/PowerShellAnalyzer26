namespace PowerShellAnalyzer.Application.Models;

public sealed record WorkspaceFileSnapshot(IReadOnlyList<WorkspaceFileMatch> Files, bool LimitReached, int UnreadableFolders);

public sealed record WorkspaceFileMatch(string FullPath, string RelativePath)
{
    public string Name { get; } = Path.GetFileName(FullPath);

    public string Folder { get; } = RelativePath.LastIndexOf('/') is var separator && separator >= 0
        ? RelativePath[..separator] : string.Empty;
}
