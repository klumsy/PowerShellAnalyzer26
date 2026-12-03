using System.Text.Json.Serialization;

namespace PowerShellAnalyzer.Application.Models;

public enum WorkspaceSessionPersistence { Disabled, Enabled }

public sealed record WorkspaceSession(string? Folder, bool ExplorerVisible, IReadOnlyList<WorkspaceSessionTab> Tabs, int ActiveTab,
    bool CrashRecoveryEnabled = false, bool IsCrashCheckpoint = false, int OmittedDrafts = 0)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkbenchLayout? Layout { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkspaceExplorerState? Explorer { get; init; }

    public const int MaxTabs = 128;
    public const int MaxDocumentCharacters = 512 * 1024;
    public const int MaxTotalDraftCharacters = 4 * 1024 * 1024 / 6;
}

public sealed record WorkspaceSessionTab(string Title, string? Path, int Caret, string? Draft, string? SavedTextHash,
    string? RecoveredFromPath = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsPinned { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkspaceTextEncoding? Encoding { get; init; }
}
