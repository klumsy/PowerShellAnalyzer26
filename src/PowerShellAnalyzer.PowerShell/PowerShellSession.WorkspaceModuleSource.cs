using System.Collections;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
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
            return ConfirmNativeWorkspaceModuleCommands(commands, bound.NativeBindings, cancellationToken)
                ? new ModuleDefinitionSelection(bound, null, bound.Export.Module) : null;
        }, cancellationToken).ConfigureAwait(false);

        if (selection?.Loaded?.Verify(cancellationToken) is { } source)
            return new(source.Target, source.Name, source.NameOffset, selection.Module, false, true, source.DiskWitness);
        if (selection?.Bound is not { } export || !await export.Witness.IsCurrentAsync(cancellationToken).ConfigureAwait(false))
            return null;

        return new(export.Export.Source, export.Export.Function.Name, export.Export.NameOffset,
            export.Export.Module, export.Export.FromDraft, false, export.Witness);
    }

    private bool ConfirmNativeWorkspaceModuleCommands(CommandInvocationIntrinsics commands, IReadOnlyList<string> names,
        CancellationToken token)
    {
        var hasFolderLoader = false;
        foreach (var name in names)
        {
            var simpleName = name[(name.LastIndexOf('\\') + 1)..];
            var importer = simpleName.Equals("Import-Module", StringComparison.OrdinalIgnoreCase);
            var expected = importer ? typeof(Microsoft.PowerShell.Commands.ImportModuleCommand) :
                simpleName.Equals(WorkspaceModuleFolderLoad.Enumerate, StringComparison.OrdinalIgnoreCase)
                    ? typeof(Microsoft.PowerShell.Commands.GetChildItemCommand) : typeof(Microsoft.PowerShell.Commands.ForEachObjectCommand);
            if (ResolveLoadedCommand(commands, name, token, out _, preferLive: true) is not CmdletInfo { ImplementingType: var actual } ||
                actual != expected) return false;
            hasFolderLoader |= !importer;
        }
        if (!hasFolderLoader) return true;

        // Invocation defaults can inject filters, recursion, or script blocks even into a literal command.
        var defaults = _runspace.SessionStateProxy.PSVariable.GetValue("PSDefaultParameterValues");
        if (defaults is not null && (!(defaults.GetType() == typeof(Hashtable) || defaults.GetType() == typeof(DefaultParameterDictionary)) ||
            ((Hashtable)defaults).Count != 0)) return false;

        token.ThrowIfCancellationRequested();
        using var query = System.Management.Automation.PowerShell.Create();
        query.Runspace = _runspace;
        // Read the metadata with the SDK cmdlet, never the member value or a custom type adapter.
        query.AddCommand(new CmdletInfo("Get-TypeData", typeof(Microsoft.PowerShell.Commands.GetTypeDataCommand)))
            .AddParameter("TypeName", new[] { "System.IO.FileInfo", "System.IO.FileSystemInfo", "System.MarshalByRefObject", "System.Object" });
        try
        {
            var types = RunWithoutBreakpoints(() => query.Invoke<TypeData>());
            return !query.HadErrors && types.All(type => type.TypeAdapter is null &&
                !type.Members.Keys.Contains("FullName", StringComparer.OrdinalIgnoreCase));
        }
        catch (RuntimeException)
        {
            return false;
        }
    }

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
            ? new(help with { SourceFileName = bound.Export.RelativePath, SourceDiskWitness = bound.Witness }, bound.NativeBindings) : null;
    }

    private sealed record ModuleSignatureSelection(CommandSignatureHelp Help, IReadOnlyList<string> NativeBindings);
}
