using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static readonly string[] CommandNameOperations = ["New-Alias", "Set-Alias", "Get-Command", "Export-ModuleMember"];

    public Task<WorkspaceRenameAnalysis> AnalyzeWorkspaceRenameAsync(WorkspaceReferenceRequest request, string newName,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        if (await TryAnalyzeParameterRenameAsync(request, newName, cancellationToken).ConfigureAwait(false) is { } parameterRename)
            return parameterRename;

        if (newName.Length > 128 || !CommandSignatureContext.IsBareName(newName) ||
            ParseReferenceSource($"function {newName} {{}}\n{newName}") is not { Errors.Length: 0 } syntax ||
            syntax.Script.EndBlock is not { Statements: [FunctionDefinitionAst, PipelineAst { PipelineElements: [CommandAst command] }] } ||
            !IsReferenceCall(command))
            return Failure("Enter one valid PowerShell function or filter name.");

        if (request.Root is not { } root)
            return Failure("Open the workspace folder to check for callers and name collisions.");
        if (await FindWorkspaceReferencesAsync(request, cancellationToken).ConfigureAwait(false) is not { } references)
            return Failure("Place the caret on a function, filter or parameter declaration, or a verified call.");
        if (references.Name.Equals(newName, StringComparison.OrdinalIgnoreCase))
            return Failure("Choose a different name. PowerShell command names are case-insensitive.");
        if (references.LimitReached || references.SkippedSources != 0)
            return Failure("The workspace scan is incomplete. Nothing can be renamed safely.");
        if (references.Entries.Any(entry => entry.Source.Path is not { } path || !WorkspaceModuleExports.IsInside(root, path)))
            return Failure("A verified reference is outside the file-backed workspace. Nothing can be renamed safely.");
        if (references.UnresolvedCalls != 0)
            return Failure("Some calls with this name could not be resolved. Nothing can be renamed safely.");
        var extension = Path.GetExtension(references.Entries[0].Source.Path);
        if (references.IsModuleExport || extension?.Equals(".psm1", StringComparison.OrdinalIgnoreCase) == true)
            return await AnalyzeModuleRenameAsync(request, references, newName, cancellationToken).ConfigureAwait(false);
        if (extension?.Equals(".ps1", StringComparison.OrdinalIgnoreCase) != true)
            return Failure("Rename supports script functions and verified literal module exports.");
        if (WorkspaceModuleExports.FindOtherRenameConsumer(request, [references.Entries[0].Source.Path!], knownRoot: null,
                cancellationToken) is { } owner)
            return Failure($"This declaration may belong to {owner}. Start from a verified call to rename a module export.");

        foreach (var source in request.Sources.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // A backtick can hide the spelling in source while preserving it in the AST.
            if (!source.Text.Contains('`') && !source.Text.Contains(newName, StringComparison.OrdinalIgnoreCase) &&
                !source.Text.Contains(references.Name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (ParseReferenceSource(source.Text) is not { Errors.Length: 0 } parsed)
                return Failure($"Could not check potential references in {source.DisplayPath}.");

            foreach (var node in parsed.Script.FindAll(node => node is CommandAst or FunctionDefinitionAst or VariableExpressionAst, true))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (node is FunctionDefinitionAst { Parent: not FunctionMemberAst } function &&
                    SameName(CommandSignatureContext.UnqualifiedName(function), newName))
                    return Failure($"A declaration already uses '{newName}' in {source.DisplayPath}.");
                if (node is VariableExpressionAst variable && IsNamePath(variable.VariablePath.UserPath, references.Name, newName))
                    return Indirect(source);
                if (node is not CommandAst call || call.CommandElements.Count == 0) continue;
                if (call.CommandElements[0] is StringConstantExpressionAst word)
                {
                    if (SameName(word.Value, newName))
                        return Failure($"A call already uses '{newName}' in {source.DisplayPath}.");
                    if (SameName(word.Value, references.Name) && !IsReferenceCall(call))
                        return Indirect(source);
                }
                var name = call.GetCommandName();
                var examinesCommands = name is not null && CommandNameOperations
                    .Any(candidate => SameName(name, candidate));
                if (call.Find(node => node is StringConstantExpressionAst literal &&
                    (IsNamePath(literal.Value, references.Name, newName) ||
                     examinesCommands && (SameName(literal.Value, references.Name) || SameName(literal.Value, newName))),
                    searchNestedScriptBlocks: false) is not null)
                    return Indirect(source);
            }
        }

        if (await CheckRenameAvailabilityAsync(newName, cancellationToken).ConfigureAwait(false) is { } conflict)
            return Failure(conflict);
        return new WorkspaceRenameAnalysis(references,
            $"Rename {references.Name} to {newName}. Review all verified edits. Aliases and computed names are not rewritten.");
    }, cancellationToken);

    private async Task<string?> CheckRenameAvailabilityAsync(string newName, CancellationToken cancellationToken)
    {
        var available = await ConfirmDefinitionAsync(commands =>
        {
            const CommandTypes kinds = CommandTypes.Alias | CommandTypes.Function | CommandTypes.Filter |
                CommandTypes.Cmdlet | CommandTypes.Configuration;
            return commands.GetCommands(newName, kinds, nameIsPattern: false).Any(IsPublicCommand) ? "conflict" : "available";
        }, cancellationToken).ConfigureAwait(false);
        return available is null ? "Could not verify the new name in the current idle runspace." :
            available == "conflict" ? $"'{newName}' is already a command in this runspace." : null;
    }

    private static WorkspaceRenameAnalysis Failure(string message) => new(null, message);

    private static WorkspaceRenameAnalysis Indirect(WorkspaceSource source) =>
        Failure($"An alias, indirect invocation, or function-provider path may use this name in {source.DisplayPath}.");

    private static bool SameName(string text, string name) =>
        text.AsSpan(text.LastIndexOf('\\') + 1).Equals(name, StringComparison.OrdinalIgnoreCase);

    private static bool IsNamePath(string text, string previous, string proposed) =>
        text.StartsWith("function:", StringComparison.OrdinalIgnoreCase) &&
        (SameName(text["function:".Length..], previous) || SameName(text["function:".Length..], proposed));
}
