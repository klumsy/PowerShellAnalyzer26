using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<SourceTypeDefinitionResult> GetSourceTypeDefinitionAsync(string text, int caret,
        WorkspaceCompletionRequest? workspace = null, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            var token = cancellationToken;
            if (workspace is not null && (workspace.Caller.Text != text || workspace.CaretOffset != caret))
                return new SourceTypeDefinitionResult(false);
            var preamble = workspace is null ? null : WorkspaceModuleCompletion.MaskWorkspacePreamble(text);
            if (caret < 0 || caret > text.Length || SourceTypeDefinitionResolver.ReadDocument(preamble?.Text ?? text) is not { } source ||
                SourceTypeDefinitionResolver.ReadSites(source, token, caret).FirstOrDefault() is not { } site)
                return new SourceTypeDefinitionResult(false);
            var missing = new SourceTypeDefinitionResult(true);
            if (site.Reference.TypeName is null ||
                await ReadSourceTypeImportsAsync(workspace, preamble, token).ConfigureAwait(false) is not { } binding ||
                SourceTypeDefinitionResolver.Bind(source, binding.Imports, token) is not { } types ||
                SourceTypeDefinitionResolver.Resolve(source, site.Reference, types, token) is not { Location: { } result })
                return missing;

            var witness = WitnessSourceTypeReceiver(binding.Witness, site.Reference.UnboundReceiver);
            if (witness is not null && !await witness.IsCurrentAsync(token).ConfigureAwait(false))
                return missing;
            return new(true, result with { Witness = witness });
        }, cancellationToken);

    private async Task<SourceTypeImports?> ReadSourceTypeImportsAsync(WorkspaceCompletionRequest? workspace,
        WorkspaceModuleCompletion.Preamble? preamble, CancellationToken token)
    {
        if (workspace is null || preamble is not { Imports.Count: > 0 }) return new(null, null);
        if (WorkspaceModuleTypeCompletion.ReadCaller(workspace, preamble) is not { } caller ||
            await CaptureWorkspaceRequirementsAsync(preamble, workspace.Caller.Text, token).ConfigureAwait(false) is not { } requirements ||
            WorkspaceModuleTypeCompletion.ReadImports(workspace, preamble, caller, requirements, token,
                allowNoTypes: true) is not { } imports)
            return null;
        return new(imports, WorkspaceModuleCompletion.WitnessNativeBindings(imports.Reader, imports.Bindings, requirements));
    }

    private IDefinitionDiskWitness? WitnessSourceTypeReceiver(IDefinitionDiskWitness? source, VariablePath? receiver) =>
        receiver is null ? source : new OutputTypeWitness(source, async token =>
            await ConfirmDefinitionAsync(_ => !HasLiveDraftVariable(receiver) ? receiver : null, token).ConfigureAwait(false) is not null);

    private sealed record SourceTypeImports(WorkspaceModuleTypeCompletion.Imports? Imports, IDefinitionDiskWitness? Witness);
}
