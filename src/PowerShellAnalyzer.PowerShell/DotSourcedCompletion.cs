using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DotSourcedCompletion
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static CompletionItem[] Append(WorkspaceCompletionRequest request, CompletionItem[] baseline,
        Func<string, bool> hasLiveCommand, CancellationToken cancellationToken)
    {
        var text = request.Caller.Text;
        var caret = request.CaretOffset;
        if ((uint)caret > (uint)text.Length)
        {
            return baseline;
        }
        // Trailing spaces are outside the command AST. The value binder must still
        // prove that the full command ends with an unoccupied named parameter.
        var anchor = caret;
        while (anchor > 0 && text[anchor - 1] is ' ' or '\t')
        {
            anchor--;
        }
        if (DotSourcedDefinitionResolver.FindCallSite(request.WorkspaceRoot, request.Caller, anchor,
                cancellationToken) is not { } site)
        {
            return baseline;
        }
        if (EditorDraftCompletion.FindSlot(text, caret, site.Script, site.Tokens) is not
            { Kind: EditorDraftCompletion.SlotKind.CommandName or EditorDraftCompletion.SlotKind.ParameterName } slot)
        {
            return DotSourcedLiteralValues.Append(request, site, baseline, hasLiveCommand, cancellationToken);
        }
        if (!ReferenceEquals(slot.Command, site.Command) ||
            slot.Kind == EditorDraftCompletion.SlotKind.ParameterName && EditorDraftScope.HasUncertainParameters(site.Command) ||
            !EditorDraftCompletion.HasCompatibleSpan(slot, baseline) ||
            DotSourcedDefinitionResolver.ReadGraph(site, request.OpenScripts, cancellationToken) is not { } graph)
        {
            return baseline;
        }

        var usingCommandName = slot.Kind == EditorDraftCompletion.SlotKind.CommandName;
        var allowLiteralValidateSet = !usingCommandName && site.CanReadLiteralValidateSet;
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
                foreach (var parameter in EditorDraftCompletion.MatchDeclaredParameters(
                    declaration.Definition, slot, cancellationToken, allowLiteralValidateSet))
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
