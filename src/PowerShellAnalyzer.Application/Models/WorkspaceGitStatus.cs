namespace PowerShellAnalyzer.Application.Models;

public sealed record WorkspaceGitEntry(string Path, char IndexStatus, char WorktreeStatus, string? OriginalPath = null)
{
    public bool IsConflict => $"{IndexStatus}{WorktreeStatus}" is "DD" or "AU" or "UD" or "UA" or "DU" or "AA" or "UU";
    public bool IsUntracked => IndexStatus == '?' && WorktreeStatus == '?';
    public bool IsDeleted => !IsConflict && (WorktreeStatus == 'D' || IndexStatus == 'D' && WorktreeStatus == ' ');
    public bool HasStagedChange => !IsUntracked && !IsConflict && IndexStatus != ' ';
    public bool HasWorkingTreeChange => IsUntracked || !IsConflict && WorktreeStatus != ' ';
    public string StagedState => IsConflict || IsUntracked || IndexStatus == ' ' ? "" : Describe(IndexStatus);
    public string WorkingTreeState => IsConflict ? "conflict" : IsUntracked ? "untracked" :
        WorktreeStatus == ' ' ? "" : Describe(WorktreeStatus);
    public string Badge => IsConflict ? "!" : IsUntracked ? "U" :
        IndexStatus is 'R' or 'C' ? IndexStatus.ToString() : (WorktreeStatus == ' ' ? IndexStatus : WorktreeStatus).ToString();
    public string Description => IsConflict ? "Git: unresolved conflict" : IsUntracked ? "Git: untracked" :
        $"Git: staged {Describe(IndexStatus)}; working tree {Describe(WorktreeStatus)}";

    private static string Describe(char status) => status switch
    {
        'A' => "added", 'D' => "deleted", 'M' => "modified", 'R' => "renamed", 'C' => "copied",
        'T' => "type changed", _ => "unchanged"
    };
}

public sealed record WorkspaceGitStatus(string WorkspacePath, string RepositoryPrefix, string? Head,
    IReadOnlyList<WorkspaceGitEntry> Entries, string? Error = null);
