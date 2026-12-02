namespace PowerShellAnalyzer.Application.Models;

public sealed record WorkspaceSource(string? Path, string DisplayPath, string Text, WorkspaceSymbolBuffer? Buffer);

public sealed record WorkspaceSources(IReadOnlyList<WorkspaceSource> Entries, int SkippedSources, bool LimitReached);

public sealed record WorkspaceReferenceRequest(string? Root, WorkspaceSource Origin, int Caret,
    WorkspaceSources Sources, IReadOnlyList<WorkspaceScriptSnapshot> OpenScripts);

public sealed record WorkspaceReference(WorkspaceSource Source, int Offset, int Length, int Line, int Column,
    string Preview, bool IsDeclaration, IDefinitionDiskWitness? Witness)
{
    public string Kind => IsDeclaration ? "Declaration" : "Call";
    public string Location => $"{Source.DisplayPath}:{Line}:{Column}";
}

public sealed record WorkspaceReferences(string Name, IReadOnlyList<WorkspaceReference> Entries,
    int SkippedSources, bool LimitReached, IDefinitionDiskWitness? AnchorWitness)
{
    public int UnresolvedCalls { get; init; }
}

public sealed record WorkspaceRenameAnalysis(WorkspaceReferences? References, string Message);
