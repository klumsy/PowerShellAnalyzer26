namespace PowerShellAnalyzer.Application.Models;

public sealed record WorkspaceScriptSnapshot(string SourcePath, string Text, long Revision);

public sealed record BufferDefinitionLocation(string Name, int NameOffset)
{
    public IDotSourcedDiskWitness? ImportWitness { get; init; }
}

public sealed record DotSourcedDefinitionRequest(
    string WorkspaceRoot, WorkspaceScriptSnapshot Caller, int CaretOffset, IReadOnlyList<WorkspaceScriptSnapshot> OpenScripts);

public sealed record WorkspaceCompletionRequest(
    string WorkspaceRoot, WorkspaceScriptSnapshot Caller, int CaretOffset, IReadOnlyList<WorkspaceScriptSnapshot> OpenScripts);

public sealed record DotSourcedDefinitionLocation(WorkspaceScriptSnapshot Target, string Name, int NameOffset)
{
    // Without a witness, Target must be the exact open snapshot supplied in the request.
    public IDotSourcedDiskWitness? DiskWitness { get; init; }
}

public interface IDotSourcedDiskWitness
{
    Task<bool> IsCurrentAsync(CancellationToken cancellationToken);
}
