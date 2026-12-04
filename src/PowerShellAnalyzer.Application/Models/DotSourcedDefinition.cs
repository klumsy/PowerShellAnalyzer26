namespace PowerShellAnalyzer.Application.Models;

public sealed record WorkspaceScriptSnapshot(string SourcePath, string Text, long Revision);

public sealed record BufferDefinitionLocation(string Name, int NameOffset)
{
    public IDefinitionDiskWitness? ImportWitness { get; init; }
}

public sealed record DotSourcedDefinitionRequest(
    string WorkspaceRoot, WorkspaceScriptSnapshot Caller, int CaretOffset, IReadOnlyList<WorkspaceScriptSnapshot> OpenScripts);

public sealed record WorkspaceCompletionRequest(
    string WorkspaceRoot, WorkspaceScriptSnapshot Caller, int CaretOffset, IReadOnlyList<WorkspaceScriptSnapshot> OpenScripts);

public sealed record DotSourcedDefinitionLocation(WorkspaceScriptSnapshot Target, string Name, int NameOffset)
{
    // Without a witness, Target must be the exact open snapshot supplied in the request.
    public IDefinitionDiskWitness? DiskWitness { get; init; }
}

public sealed record LoadedDefinitionLocation(WorkspaceScriptSnapshot Target, string Name, int NameOffset,
    IDefinitionDiskWitness DiskWitness);

public sealed record WorkspaceModuleDefinitionLocation(WorkspaceScriptSnapshot Target, string Name, int NameOffset,
    string? ModuleName, bool FromOpenDraft, bool IsLoaded, IDefinitionDiskWitness DiskWitness)
{
    public WorkspaceModuleImportKind ImportKind { get; init; }
    public WorkspaceModuleRenameScope? RenameScope { get; init; }
}

public sealed record WorkspaceScriptDefinitionLocation(WorkspaceScriptSnapshot Target, int Offset,
    bool FromOpenDraft, IDefinitionDiskWitness DiskWitness);

public sealed record SourceParameterUse(string Spelling, int CommandOffset);
public sealed record SourceParameterDeclaration(string Name, int Offset);

public interface IDefinitionDiskWitness
{
    Task<bool> IsCurrentAsync(CancellationToken cancellationToken);
}
