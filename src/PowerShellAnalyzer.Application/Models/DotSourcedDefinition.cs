namespace PowerShellAnalyzer.Application.Models;

public sealed record WorkspaceScriptSnapshot(string SourcePath, string Text, long Revision);

public sealed record DotSourcedDefinitionRequest(
    string WorkspaceRoot, WorkspaceScriptSnapshot Caller, int CaretOffset, IReadOnlyList<WorkspaceScriptSnapshot> OpenScripts);

public sealed record WorkspaceCompletionRequest(
    string WorkspaceRoot, WorkspaceScriptSnapshot Caller, int CaretOffset, IReadOnlyList<WorkspaceScriptSnapshot> OpenScripts);

// Target is the exact snapshot supplied in OpenScripts, not an independently loaded file.
public sealed record DotSourcedDefinitionLocation(WorkspaceScriptSnapshot Target, string Name, int NameOffset);
