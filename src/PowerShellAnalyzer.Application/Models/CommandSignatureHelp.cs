namespace PowerShellAnalyzer.Application.Models;

public sealed record CommandSignatureHelp(
    string CommandName,
    string? InvocationName,
    string? ModuleName,
    IReadOnlyList<CommandSignatureSet> Signatures,
    int SelectedIndex = 0,
    CommandSignatureSource Source = CommandSignatureSource.Runspace);

public enum CommandSignatureSource
{
    Runspace,
    EditorDraft,
    DebuggerFrame
}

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
