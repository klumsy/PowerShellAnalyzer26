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
            if (SourceTypeDefinitionResolver.ReadSyntax(preamble?.Text ?? text, caret, token) is not { } syntax)
                return new SourceTypeDefinitionResult(false);
            var missing = new SourceTypeDefinitionResult(true);
            if (syntax.Reference.TypeName is null) return missing;

            WorkspaceModuleTypeCompletion.Imports? imports = null;
            IDefinitionDiskWitness? witness = null;
            if (workspace is not null && preamble is { Imports.Count: > 0 })
            {
                if (WorkspaceModuleTypeCompletion.ReadCaller(workspace, preamble) is not { } caller ||
                    await CaptureWorkspaceRequirementsAsync(preamble, text, token).ConfigureAwait(false) is not { } requirements ||
                    WorkspaceModuleTypeCompletion.ReadImports(workspace, preamble, caller, requirements, token,
                        allowNoTypes: true) is not { } verified)
                    return missing;
                imports = verified;
                witness = WorkspaceModuleCompletion.WitnessNativeBindings(verified.Reader, verified.Bindings, requirements);
            }
            if (SourceTypeDefinitionResolver.Resolve(syntax, imports, token) is not { } result)
                return missing;

            if (syntax.Reference.UnboundReceiver is { } receiver)
                witness = new OutputTypeWitness(witness, async ct =>
                    await ConfirmDefinitionAsync(_ => !HasLiveDraftVariable(receiver) ? receiver : null, ct).ConfigureAwait(false) is not null);
            if (witness is not null && !await witness.IsCurrentAsync(token).ConfigureAwait(false))
                return missing;
            return new(true, result with { Witness = witness });
        }, cancellationToken);
}
