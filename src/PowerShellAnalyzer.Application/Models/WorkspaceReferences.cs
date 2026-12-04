namespace PowerShellAnalyzer.Application.Models;

public sealed record WorkspaceSource(string? Path, string DisplayPath, string Text, WorkspaceSymbolBuffer? Buffer)
{
    public string ShortDisplayPath => System.IO.Path.IsPathFullyQualified(DisplayPath)
        ? System.IO.Path.GetFileName(DisplayPath) : DisplayPath;
}

public sealed record WorkspaceSources(IReadOnlyList<WorkspaceSource> Entries, int SkippedSources, bool LimitReached);

public sealed record WorkspaceReferenceRequest(string? Root, WorkspaceSource Origin, int Caret,
    WorkspaceSources Sources, IReadOnlyList<WorkspaceScriptSnapshot> OpenScripts);

public enum WorkspaceModuleImportKind { Direct, Alias, Prefixed, PrefixedAlias }

public sealed record WorkspaceReference(WorkspaceSource Source, int Offset, int Length, int Line, int Column,
    string Preview, bool IsDeclaration, IDefinitionDiskWitness? Witness)
{
    public string Kind => RenameRole ?? FileAccess ?? ParameterAccess ?? VariableAccess ?? TypeAccess ?? (IsDeclaration ? "Declaration" : ModuleImport switch
    {
        WorkspaceModuleImportKind.Alias => "Module alias",
        WorkspaceModuleImportKind.Prefixed => "Prefixed call",
        WorkspaceModuleImportKind.PrefixedAlias => "Prefixed alias",
        _ => "Call"
    });
    public WorkspaceModuleImportKind? ModuleImport { get; init; }
    public string? VariableAccess { get; init; }
    public string? ParameterAccess { get; init; }
    public string? FileAccess { get; init; }
    public string? TypeAccess { get; init; }
    public string? RenameRole { get; init; }
    public WorkspaceRenameSpelling? RenameSpelling { get; init; }
    public string Location => $"{Source.DisplayPath}:{Line}:{Column}";
    public bool IsSourceCandidate { get; init; }
    public string HierarchyLocation => $"{Source.ShortDisplayPath}:{Line}:{Column}" + (IsSourceCandidate ? " | Source candidate" : "");
}

public sealed record WorkspaceRenameSpelling(string Before, string After);

public sealed record WorkspaceModuleRenameScope(string RootScriptPath, IReadOnlyList<WorkspaceScriptSnapshot> Sources)
{
    public IReadOnlyList<WorkspaceModuleExportList> FunctionLists { get; init; } = [];
}

public sealed record WorkspaceModuleExportList(IReadOnlyList<WorkspaceModuleExportLiteral> Literals,
    IReadOnlyList<WorkspaceModuleExportVariable> Variables);

public readonly record struct WorkspaceModuleExportLiteral(string Path, int Offset, string Value);
public readonly record struct WorkspaceModuleExportVariable(string Path, int Offset, string Name);

public sealed record WorkspaceReferences(string Name, IReadOnlyList<WorkspaceReference> Entries,
    int SkippedSources, bool LimitReached, IDefinitionDiskWitness? AnchorWitness)
{
    public int UnresolvedCalls { get; init; }
    public bool IsModuleExport { get; init; }
    public WorkspaceModuleRenameScope? ModuleRenameScope { get; init; }
    public bool IsSourceVariable { get; init; }
    public bool IsSourceParameter { get; init; }
    public bool IsSourceType { get; init; }
    public int UnresolvedTypeSites { get; init; }
    public int OmittedVariableSites { get; init; }
}

public sealed record SourceVariableNavigation(bool IsVariable, WorkspaceReferences? References)
{
    public WorkspaceReference? Definition => References?.Entries.FirstOrDefault();
}

public sealed record WorkspaceRenameAnalysis(WorkspaceReferences? References, string Message);

public sealed record WorkspaceCallGroup(string Name, WorkspaceReference? Declaration, IReadOnlyList<WorkspaceReference> Sites)
{
    public string Location => Declaration?.Location ?? Sites[0].Source.DisplayPath;
    public string HierarchyLocation => (Declaration?.HierarchyLocation ?? Sites[0].Source.ShortDisplayPath) +
        (Sites.Any(site => site.IsSourceCandidate) ? " | Includes source candidates" : "");
}

public sealed record WorkspaceCallHierarchy(string Name, WorkspaceReference Declaration,
    IReadOnlyList<WorkspaceCallGroup> Callers, IReadOnlyList<WorkspaceCallGroup> Callees,
    int UnboundIncoming, int UnboundOutgoing, int SkippedSources, bool LimitReached, bool IsCandidateAnchor);
