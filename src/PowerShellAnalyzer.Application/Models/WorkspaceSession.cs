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

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkspaceTabFolds? Folds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkspaceTabEditorView? EditorView { get; init; }
}

public sealed record WorkspaceTabEditorView(string SourceHash, WorkspaceEditorPane? Primary, WorkspaceEditorPane? Secondary)
{
    public bool IsUsable() => SourceHash is { Length: 64 } && SourceHash.All(Uri.IsHexDigit) &&
        (Primary is not null || Secondary is not null) && Primary?.IsUsable() != false && Secondary?.IsUsable() != false;
}

public sealed record WorkspaceEditorPane(int Caret, int Anchor, int Active, double HorizontalOffset, double VerticalOffset)
{
    public bool IsUsable() => IsOffset(Caret) && IsOffset(Anchor) && IsOffset(Active) &&
        IsScroll(HorizontalOffset) && IsScroll(VerticalOffset);

    private static bool IsOffset(int value) => value is >= 0 and <= WorkspaceSession.MaxDocumentCharacters;
    private static bool IsScroll(double value) => value is >= 0 and <= 32_000_000;
}

public sealed record WorkspaceFoldAnchor(int Offset, ScriptFoldKind Kind);

public sealed record WorkspaceTabFolds(string SourceHash, IReadOnlyList<WorkspaceFoldAnchor> Primary,
    IReadOnlyList<WorkspaceFoldAnchor> Secondary)
{
    public const int MaxPerPane = 96;
    public const int MaxPerSession = 1536;

    public bool IsUsable() => SourceHash is { Length: 64 } && SourceHash.All(Uri.IsHexDigit) &&
        IsPaneValid(Primary) && IsPaneValid(Secondary) && Primary.Count + Secondary.Count > 0;

    private static bool IsPaneValid(IReadOnlyList<WorkspaceFoldAnchor>? entries) =>
        entries is { Count: <= MaxPerPane } &&
        entries.All(entry => entry is not null && entry.Offset is >= 0 and < WorkspaceSession.MaxDocumentCharacters &&
            Enum.IsDefined(entry.Kind)) && entries.Distinct().Count() == entries.Count;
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
