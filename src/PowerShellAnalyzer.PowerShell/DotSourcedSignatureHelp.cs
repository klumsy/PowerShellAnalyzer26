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
                Math.Min(request.CaretOffset, call.EndOffset), allowLocalDeclarations: true, cancellationToken) is not { } site ||
            site.Command.Extent.StartOffset != call.StartOffset || site.Command.Extent.EndOffset != call.EndOffset ||
            site.LocalNames.Contains(context.InvocationName) ||
            DotSourcedDefinitionResolver.ReadSibling(site, request.OpenScripts, cancellationToken, allowDisk: true) is not { } sibling)
        {
            return null;
        }

        var matches = sibling.Declarations.Where(declaration =>
            declaration.Definition.Name.Equals(site.Name.Value, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        var source = sibling.DiskVersion is null ? CommandSignatureSource.DotSourcedDraft : CommandSignatureSource.DotSourcedDisk;
        return matches is [var match] &&
            DraftFunctionSignature.Read(match.Definition, cancellationToken) is { } signature &&
            StaticCommandSignatures.ProjectDeclaration(match.Definition.Name, signature, context, moduleName: null, source) is { } help
            ? new(help with { SourceFileName = Path.GetFileName(sibling.Snapshot.SourcePath) },
                site.CallerPath, site.SiblingPath, sibling.DiskVersion)
            : null;
    }

    internal sealed record Projection(CommandSignatureHelp Help, string CallerPath, string SiblingPath, DiskSiblingSource.Stamp? DiskVersion)
    {
        public CommandSignatureHelp? GetCurrentHelp(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return DiskVersion is not { } version ||
                DiskSiblingSource.IsOrdinaryFile(CallerPath, cancellationToken) &&
                DiskSiblingSource.IsCurrent(SiblingPath, version, cancellationToken)
                ? Help : null;
        }
    }
}
