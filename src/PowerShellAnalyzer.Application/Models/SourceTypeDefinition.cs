namespace PowerShellAnalyzer.Application.Models;

public sealed record SourceTypeDefinitionResult(bool IsTypeReference, SourceTypeDefinitionLocation? Location = null);

public sealed record SourceTypeDefinitionLocation(string Name, int Offset, WorkspaceScriptSnapshot? Target,
    bool FromOpenDraft, string? Module, IDefinitionDiskWitness? Witness);
