using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DotSourcedSignatureHelp
{
    public static Projection? Project(WorkspaceSignatureHelpRequest request, CommandSignatureContext context,
        CancellationToken cancellationToken)
    {
        var call = context.Command.Extent;
        // Signature help can own whitespace immediately after an invocation. The
        // signature context already proved that gap belongs to this command.
        if (EditorDraftScope.HasUncertainParameters(context.Command) ||
            DotSourcedDefinitionResolver.FindCallSite(request.WorkspaceRoot, request.Caller,
                Math.Min(request.CaretOffset, call.EndOffset), cancellationToken) is not { } site ||
            site.Command.Extent.StartOffset != call.StartOffset || site.Command.Extent.EndOffset != call.EndOffset ||
            site.LocalNames.Contains(context.InvocationName) ||
            DotSourcedDefinitionResolver.ReadGraph(site, request.OpenScripts, cancellationToken) is not { } graph ||
            graph.Find(site.Name.Value) is not { } match)
        {
            return null;
        }

        var source = match.Source.DiskVersion is null ? CommandSignatureSource.DotSourcedDraft : CommandSignatureSource.DotSourcedDisk;
        return DraftFunctionSignature.Read(match.Definition, cancellationToken,
                allowLiteralValidateSet: site.CanReadLiteralChoices, allowLiteralHints: site.CanReadLiteralChoices) is { } signature &&
            StaticCommandSignatures.ProjectDeclaration(match.Definition.Name, signature, context, moduleName: null, source) is { } help
            ? new(help with { SourceFileName = match.Source.RelativePath }, graph)
            : null;
    }

    internal sealed record Projection(CommandSignatureHelp Help, DotSourcedDefinitionResolver.HelperGraph Graph)
    {
        public CommandSignatureHelp? GetCurrentHelp(CancellationToken cancellationToken)
        {
            return Graph.IsCurrent(cancellationToken) ? Help : null;
        }
    }
}
