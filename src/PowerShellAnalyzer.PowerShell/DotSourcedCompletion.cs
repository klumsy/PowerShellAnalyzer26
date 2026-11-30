using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DotSourcedCompletion
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static CompletionItem[] Append(WorkspaceCompletionRequest request, CompletionItem[] baseline,
        Func<string, bool> hasLiveCommand, CancellationToken cancellationToken)
    {
        if (DotSourcedDefinitionResolver.FindCallSite(request.WorkspaceRoot, request.Caller, request.CaretOffset,
                allowLocalDeclarations: true, cancellationToken) is not { } site ||
            EditorDraftCompletion.FindSlot(request.Caller.Text, request.CaretOffset, site.Script, site.Tokens) is not
                { Kind: EditorDraftCompletion.SlotKind.CommandName or EditorDraftCompletion.SlotKind.ParameterName } slot ||
            !ReferenceEquals(slot.Command, site.Command) ||
            slot.Kind == EditorDraftCompletion.SlotKind.ParameterName && EditorDraftCompletion.HasUncertainParameters(site.Command) ||
            !EditorDraftCompletion.HasCompatibleSpan(slot, baseline) ||
            DotSourcedDefinitionResolver.ReadSibling(site, request.OpenScripts, cancellationToken, allowDisk: true) is not { } sibling)
        {
            return baseline;
        }

        var usingCommandName = slot.Kind == EditorDraftCompletion.SlotKind.CommandName;
        var seen = baseline.Select(item => item.CompletionText).ToHashSet(Names);
        var additions = new List<CompletionItem>();
        var fileName = Path.GetFileName(sibling.Snapshot.SourcePath);
        foreach (var group in sibling.Declarations.Where(declaration => slot.Matches(declaration.Definition.Name))
            .GroupBy(declaration => declaration.Definition.Name, Names))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (group.Take(2).ToArray() is not [var declaration] || site.LocalNames.Contains(group.Key) ||
                usingCommandName && seen.Contains(group.Key) || hasLiveCommand(group.Key))
            {
                continue;
            }

            if (usingCommandName)
            {
                Add(declaration.NameToken.Text, declaration.NameToken.Text, $"Dot-sourced function in {fileName}", CompletionKind.Command);
            }
            else
            {
                foreach (var parameter in EditorDraftCompletion.MatchDeclaredParameters(declaration.Definition, slot, cancellationToken))
                {
                    Add("-" + parameter, parameter, $"Declared parameter of {group.Key} in {fileName}", CompletionKind.ParameterName);
                }
            }
        }

        if (additions.Count == 0 || sibling.DiskVersion is { } version &&
            (!DiskSiblingSource.IsOrdinaryFile(site.CallerPath, cancellationToken) ||
             !DiskSiblingSource.IsCurrent(site.SiblingPath, version, cancellationToken)))
        {
            return baseline;
        }
        return [.. baseline, .. additions];

        void Add(string text, string label, string tooltip, CompletionKind kind)
        {
            if (seen.Add(text))
            {
                additions.Add(new(text, label, tooltip, slot.Extent.StartOffset,
                    slot.Extent.EndOffset - slot.Extent.StartOffset, kind));
            }
        }
    }
}
