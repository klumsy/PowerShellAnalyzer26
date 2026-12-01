namespace PowerShellAnalyzer.Application.Models;

public enum WorkspaceSessionPersistence { Disabled, Enabled }

public sealed record WorkspaceSession(string? Folder, bool ExplorerVisible, IReadOnlyList<WorkspaceSessionTab> Tabs, int ActiveTab)
{
    public const int MaxTabs = 128;
    public const int MaxDocumentCharacters = 512 * 1024;
}

public sealed record WorkspaceSessionTab(string Title, string? Path, int Caret, string? Draft, string? SavedTextHash,
    string? RecoveredFromPath = null);
