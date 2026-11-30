using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DotSourcedSignatureHelp
{
    public static CommandSignatureHelp? Project(WorkspaceSignatureHelpRequest request, CommandSignatureContext context,
        CancellationToken cancellationToken)
    {
        var call = context.Command.Extent;
        // Signature help can own whitespace immediately after an invocation. The
        // signature context already proved that gap belongs to this command.
        if (request.OpenScripts.Count == 0 || EditorDraftScope.HasUncertainParameters(context.Command) ||
            DotSourcedDefinitionResolver.FindCallSite(request.WorkspaceRoot, request.Caller,
                Math.Min(request.CaretOffset, call.EndOffset), allowLocalDeclarations: true, cancellationToken) is not { } site ||
            site.Command.Extent.StartOffset != call.StartOffset || site.Command.Extent.EndOffset != call.EndOffset ||
            site.LocalNames.Contains(context.InvocationName) ||
            DotSourcedDefinitionResolver.ReadSibling(site, request.OpenScripts, cancellationToken, allowDisk: false) is not { } sibling)
        {
            return null;
        }

        var matches = sibling.Declarations.Where(declaration =>
            declaration.Definition.Name.Equals(site.Name.Value, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches is [var match] &&
            DraftFunctionSignature.Read(match.Definition, cancellationToken) is { } signature &&
            StaticCommandSignatures.ProjectDeclaration(match.Definition.Name, signature, context, moduleName: null,
                CommandSignatureSource.DotSourcedDraft) is { } help
            ? help with { SourceFileName = Path.GetFileName(sibling.Snapshot.SourcePath) }
            : null;
    }
}
