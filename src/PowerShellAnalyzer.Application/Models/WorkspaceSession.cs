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

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkspaceTabBookmarks? Bookmarks { get; init; }
}

public sealed record WorkspaceTabBookmarks(string SourceHash, IReadOnlyList<int> Lines)
{
    public const int MaxLines = 64;

    public bool IsUsable() =>
        SourceHash is { Length: 64 } && SourceHash.All(Uri.IsHexDigit) &&
        Lines is { Count: > 0 and <= MaxLines } &&
        Lines.All(line => line is > 0 and <= WorkspaceSession.MaxDocumentCharacters + 1) &&
        Lines.Distinct().Count() == Lines.Count;
}
