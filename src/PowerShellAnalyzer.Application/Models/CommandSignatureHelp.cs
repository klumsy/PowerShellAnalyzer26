namespace PowerShellAnalyzer.Application.Models;

public sealed record CommandSignatureHelp(
    string CommandName,
    string? InvocationName,
    string? ModuleName,
    IReadOnlyList<CommandSignatureSet> Signatures,
    int SelectedIndex = 0,
    CommandSignatureSource Source = CommandSignatureSource.Runspace)
{
    public string? SourceFileName { get; init; }
    /// <summary>Validates the disk dependencies of source-only help before it is presented.</summary>
    public IDefinitionDiskWitness? SourceDiskWitness { get; init; }
    public bool IsDotNetMethod { get; init; }
    public bool IsPowerShellMethod { get; init; }
    public bool IsMethodSignature => IsDotNetMethod || IsPowerShellMethod;

    /// <summary>The start of the command invocation in the caller text, not the declaration.</summary>
    public int? InvocationStartOffset { get; init; }

    /// <summary>The end of the command name's extent in the caller, including any closing quote.</summary>
    public int? InvocationNameEndOffset { get; init; }
}

public enum CommandSignatureSource
{
    Runspace,
    EditorDraft,
    DebuggerFrame,
    DotSourcedDraft,
    DotSourcedDisk,
    DebuggerCaller,
    LocalModuleDraft,
    LocalModuleDisk,
    LocalScriptDraft,
    LocalScriptDisk
}

public sealed record WorkspaceSignatureHelpRequest(
    string WorkspaceRoot, WorkspaceScriptSnapshot Caller, int CaretOffset, IReadOnlyList<WorkspaceScriptSnapshot> OpenScripts);

public sealed record CommandSignatureSet(
    string Name,
    string Syntax,
    bool IsDefault,
    string? ActiveParameter,
    IReadOnlyList<CommandSignatureParameter> Parameters);

public sealed record CommandSignatureParameter(
    string Name,
    string TypeName,
    bool IsMandatory,
    int? Position,
    bool TakesPipelineInput);
