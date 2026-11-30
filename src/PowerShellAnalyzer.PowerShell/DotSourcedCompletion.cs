using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DotSourcedCompletion
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static CompletionItem[] Append(WorkspaceCompletionRequest request, CompletionItem[] baseline,
        Func<string, bool> hasLiveCommand, CancellationToken cancellationToken)
    {
        if (DotSourcedDefinitionResolver.FindCallSite(request.WorkspaceRoot, request.Caller, request.CaretOffset,
                cancellationToken) is not { } site ||
            EditorDraftCompletion.FindSlot(request.Caller.Text, request.CaretOffset, site.Script, site.Tokens) is not
                { Kind: EditorDraftCompletion.SlotKind.CommandName or EditorDraftCompletion.SlotKind.ParameterName } slot ||
            !ReferenceEquals(slot.Command, site.Command) ||
            slot.Kind == EditorDraftCompletion.SlotKind.ParameterName && EditorDraftScope.HasUncertainParameters(site.Command) ||
            !EditorDraftCompletion.HasCompatibleSpan(slot, baseline) ||
            DotSourcedDefinitionResolver.ReadGraph(site, request.OpenScripts, cancellationToken) is not { } graph)
        {
            return baseline;
        }

        var usingCommandName = slot.Kind == EditorDraftCompletion.SlotKind.CommandName;
        var seen = baseline.Select(item => item.CompletionText).ToHashSet(Names);
        var additions = new List<CompletionItem>();
        foreach (var declaration in graph.Declarations.Where(item => slot.Matches(item.Definition.Name)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = declaration.Definition.Name;
            var helperPath = declaration.Source.RelativePath;
            if (site.LocalNames.Contains(name) || usingCommandName && seen.Contains(name) || hasLiveCommand(name))
            {
                continue;
            }

            if (usingCommandName)
            {
                Add(declaration.NameToken.Text, declaration.NameToken.Text, $"Dot-sourced function in {helperPath}", CompletionKind.Command);
            }
            else
            {
                foreach (var parameter in EditorDraftCompletion.MatchDeclaredParameters(declaration.Definition, slot, cancellationToken))
                {
                    Add("-" + parameter, parameter, $"Declared parameter of {name} in {helperPath}", CompletionKind.ParameterName);
                }
            }
        }

        if (additions.Count == 0 || !graph.IsCurrent(cancellationToken))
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
