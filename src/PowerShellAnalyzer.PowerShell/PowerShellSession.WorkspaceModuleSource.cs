using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<WorkspaceModuleDefinitionLocation?> GetWorkspaceModuleDefinitionAsync(
        WorkspaceCompletionRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(() => FindWorkspaceModuleDefinitionAsync(request, cancellationToken), cancellationToken);

    private async Task<WorkspaceModuleDefinitionLocation?> FindWorkspaceModuleDefinitionAsync(
        WorkspaceCompletionRequest request, CancellationToken cancellationToken)
    {
        var preamble = WorkspaceModuleCompletion.MaskLocalUsingPreamble(request.Caller.Text);
        if (WorkspaceModuleCompletion.Resolve(request, preamble?.Text ?? request.Caller.Text, preamble,
                context: null, cancellationToken) is not { } bound)
            return null;

        // Capture loaded metadata inside the gate, but do not read source files there.
        var selection = await ConfirmDefinitionAsync(commands =>
        {
            var command = ResolveLoadedCommand(commands, bound.InvocationName, cancellationToken, out var blocksDraft, preferLive: true);
            if (blocksDraft)
            {
                return command is FunctionInfo function && LoadedCommandDefinition.Capture(function) is { } loaded
                    ? new ModuleDefinitionSelection(null, loaded, function.ModuleName) : null;
            }
            return bound.Importers.All(importer => IsNativeModuleImporter(commands, importer, cancellationToken))
                ? new ModuleDefinitionSelection(bound, null, bound.Export.Module) : null;
        }, cancellationToken).ConfigureAwait(false);

        if (selection?.Loaded?.Verify(cancellationToken) is { } source)
            return new(source.Target, source.Name, source.NameOffset, selection.Module, false, true, source.DiskWitness);
        if (selection?.Bound is not { } export || !await export.Witness.IsCurrentAsync(cancellationToken).ConfigureAwait(false))
            return null;

        return new(export.Export.Source, export.Export.Function.Name, export.Export.NameOffset,
            export.Export.Module, export.Export.FromDraft, false, export.Witness);
    }

    private static bool IsNativeModuleImporter(CommandInvocationIntrinsics commands, string name, CancellationToken token) =>
        ResolveLoadedCommand(commands, name, token, out _, preferLive: true) is CmdletInfo { ImplementingType: var type } &&
        type == typeof(Microsoft.PowerShell.Commands.ImportModuleCommand);

    private sealed record ModuleDefinitionSelection(WorkspaceModuleCompletion.BoundExport? Bound,
        LoadedCommandDefinition.Source? Loaded, string? Module);

    private static ModuleSignatureSelection? ReadWorkspaceModuleSignature(WorkspaceSignatureHelpRequest request,
        string source, WorkspaceModuleCompletion.Preamble? preamble, CommandSignatureContext context, CancellationToken token)
    {
        if (WorkspaceModuleCompletion.Resolve(new(request.WorkspaceRoot, request.Caller, request.CaretOffset, request.OpenScripts),
                source, preamble, context, token) is not { } bound ||
            DraftFunctionSignature.Read(bound.Export.Function, token, allowLiteralValidateSet: bound.Export.LiteralValues) is not { } signature)
            return null;
        var origin = bound.Export.FromDraft ? CommandSignatureSource.LocalModuleDraft : CommandSignatureSource.LocalModuleDisk;
        return StaticCommandSignatures.ProjectDeclaration(bound.Export.Function.Name, signature, context, bound.Export.Module, origin) is { } help
            ? new(help with { SourceFileName = bound.Export.RelativePath, SourceDiskWitness = bound.Witness }, bound.Importers) : null;
    }

    private sealed record ModuleSignatureSelection(CommandSignatureHelp Help, IReadOnlyList<string> Importers);
}
