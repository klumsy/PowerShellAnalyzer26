using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceVariableNavigationResolver
{
    private static readonly SourceVariableNavigation NotVariable = new(false, null);
    private static readonly SourceVariableNavigation Unbound = new(true, null);

    internal static bool MightBeVariable(string source, int caret)
    {
        if ((uint)caret > (uint)source.Length || source.Length == 0) return false;
        var start = source.AsSpan(0, caret).LastIndexOfAny('\r', '\n') + 1;
        return source.AsSpan(start, Math.Min(caret + 1, source.Length) - start).ContainsAny('$', '@');
    }

    internal static SourceVariableNavigation Find(WorkspaceSource source, int caret, CancellationToken token)
    {
        if (!MightBeVariable(source.Text, caret)) return NotVariable;
        token.ThrowIfCancellationRequested();
        // Use only inert parsing. A source lookup must not import a module or discover a type.
        var masked = PowerShellScriptParseService.MaskWorkspaceModulePreamble(source.Text);
        if (PowerShellScriptParseService.ParseGuardedEditorSource(masked, out _, out var errors) is not { } root)
            return NotVariable;
        var variables = root.FindAll(node => node is VariableExpressionAst, searchNestedScriptBlocks: true)
            .Cast<VariableExpressionAst>().ToArray();
        var selected = SelectVariable(variables, caret);
        if (selected is null) return NotVariable;
        if (errors.Length != 0 || ParseName(selected) is not { } selectedName || FindOwner(selected, root) is not { } owner)
            return Unbound;

        var sites = new List<Site>();
        var omitted = 0;
        foreach (var variable in variables)
        {
            token.ThrowIfCancellationRequested();
            if (ParseName(variable) is not { } name || !name.Name.Equals(selectedName.Name, StringComparison.OrdinalIgnoreCase))
                continue;
            var candidateOwner = FindOwner(variable, root);
            var site = Classify(variable, name.ExplicitLocal);
            if (ReferenceEquals(owner, candidateOwner) && site is not null)
                sites.Add(site);
            else if (candidateOwner is null || site is { Access: Access.Read or Access.ReadWrite, ExplicitLocal: false })
                omitted++;
        }
        if (sites.FirstOrDefault(site => ReferenceEquals(site.Node, selected)) is not { } atCaret)
            return Unbound;

        var declaration = sites.Where(site => site.Access == Access.Parameter).MinBy(site => site.Node.Extent.StartOffset);
        var initializers = sites.Where(site => site.Initializer is not null).OrderBy(site => site.Node.Extent.StartOffset).ToArray();
        if (declaration is null && initializers.Length == 0) return Unbound;

        // Without explicit local scope, a read before a parameter/initializer can fall back to a caller.
        // Never make that read look like it belongs to the later local.
        var included = sites.Where(IsLocalReference).OrderBy(site => site.Node.Extent.StartOffset).ToArray();
        if (!included.Contains(atCaret)) return Unbound;
        var primary = declaration ?? initializers[0];
        var definition = PickDefinition(atCaret, primary);
        var rows = new[] { definition }.Concat(included.Where(site => !ReferenceEquals(site, definition)))
            .Select(site => Project(source, site, ReferenceEquals(site, definition))).ToArray();
        return new(true, new WorkspaceReferences("$" + selectedName.Name, rows, 0, false, null)
        {
            IsSourceVariable = true,
            OmittedVariableSites = omitted + sites.Count - included.Length
        });

        bool IsLocalReference(Site site) => site.Access is Access.Parameter or Access.Write ||
            (!IsParameterDefault(site.Node) &&
            (site.ExplicitLocal || declaration is not null || initializers.Any(initializer => Precedes(initializer, site))));

        Site PickDefinition(Site site, Site fallback)
        {
            if (site.Access == Access.Parameter) return site;
            if (site.Initializer is not null) return site;
            return initializers.LastOrDefault(initializer => Precedes(initializer, site) &&
                ReferenceEquals(initializer.Block, site.Block)) ??
                initializers.LastOrDefault(initializer => Precedes(initializer, site)) ?? fallback;
        }
    }

    private static VariableExpressionAst? SelectVariable(IReadOnlyList<VariableExpressionAst> variables, int caret) =>
        variables.Where(variable => variable.Extent.StartOffset <= caret && caret < variable.Extent.EndOffset)
            .MinBy(variable => variable.Extent.EndOffset - variable.Extent.StartOffset) ??
        variables.Where(variable => variable.Extent.EndOffset == caret)
            .MinBy(variable => variable.Extent.EndOffset - variable.Extent.StartOffset);

    private static (string Name, bool ExplicitLocal)? ParseName(VariableExpressionAst node)
    {
        if (node.Parent is UsingExpressionAst || !(node.VariablePath.IsUnqualified || node.VariablePath.IsLocal || node.VariablePath.IsPrivate))
            return null;
        var path = node.VariablePath.UserPath;
        var name = path[(path.IndexOf(':') + 1)..];
        return name.Length > 0 && name is not ("?" or "^" or "$" or "_")
            ? (name, node.VariablePath.IsLocal || node.VariablePath.IsPrivate) : null;
    }

    private static ScriptBlockAst? FindOwner(VariableExpressionAst node, ScriptBlockAst root)
    {
        for (var ancestor = node.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor is FunctionDefinitionAst { IsWorkflow: false } function) return function.Body; // Inline parameters.
            if (ancestor is ScriptBlockAst block)
                return ReferenceEquals(block, root) || block.Parent is FunctionDefinitionAst { IsWorkflow: false }
                    ? block : null;
        }
        return null;
    }

    private static Site? Classify(VariableExpressionAst variable, bool explicitLocal)
    {
        var block = FindNamedBlock(variable);
        if (variable.Parent is ParameterAst parameter && ReferenceEquals(parameter.Name, variable))
            return new(variable, explicitLocal, Access.Parameter, block, null);
        if (variable.Parent is ForEachStatementAst loop && ReferenceEquals(loop.Variable, variable))
            return new(variable, explicitLocal, Access.Write, block, loop);
        Ast target = variable;
        while (target.Parent is ConvertExpressionAst cast && ReferenceEquals(cast.Child, target))
            target = cast;
        if (target.Parent is AssignmentStatementAst assignment && ReferenceEquals(assignment.Left, target))
        {
            var simple = assignment.Operator == TokenKind.Equals;
            var straightLine = simple && ReferenceEquals(assignment.Parent, block);
            return new(variable, explicitLocal, simple ? Access.Write : Access.ReadWrite, block,
                straightLine ? assignment : null);
        }
        if (target.Parent is UnaryExpressionAst unary && unary.TokenKind is TokenKind.PlusPlus or TokenKind.MinusMinus
            or TokenKind.PostfixPlusPlus or TokenKind.PostfixMinusMinus)
            return new(variable, explicitLocal, Access.ReadWrite, block, null);
        return new(variable, explicitLocal, Access.Read, block, null);
    }

    private static NamedBlockAst? FindNamedBlock(Ast node)
    {
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is NamedBlockAst block) return block;
            if (parent is ScriptBlockAst or FunctionDefinitionAst) break;
        }
        return null;
    }

    private static bool IsParameterDefault(Ast node)
    {
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is ParameterAst) return true;
            if (parent is NamedBlockAst or ScriptBlockAst or FunctionDefinitionAst) break;
        }
        return false;
    }

    private static bool Precedes(Site initializer, Site site) => initializer.Initializer switch
    {
        ForEachStatementAst loop => loop.Body.Extent.StartOffset <= site.Node.Extent.StartOffset &&
            site.Node.Extent.EndOffset <= loop.Body.Extent.EndOffset,
        AssignmentStatementAst statement => ReferenceEquals(initializer.Block, site.Block)
            ? statement.Extent.EndOffset <= site.Node.Extent.StartOffset
            : initializer.Block?.BlockKind == TokenKind.Begin && site.Block?.BlockKind is TokenKind.Process or TokenKind.End,
        _ => false
    };

    private static WorkspaceReference Project(WorkspaceSource source, Site site, bool definition)
    {
        var extent = site.Node.Extent;
        var lineStart = extent.StartOffset - extent.StartColumnNumber + 1;
        var preview = source.Text.AsSpan(lineStart, Math.Min(200, source.Text.Length - lineStart));
        var end = preview.IndexOfAny('\r', '\n');
        if (end >= 0) preview = preview[..end];
        return new(source, extent.StartOffset, extent.EndOffset - extent.StartOffset, extent.StartLineNumber,
            extent.StartColumnNumber, preview.Trim().ToString(), definition, null)
        {
            VariableAccess = site.Access switch
            {
                Access.Parameter => "Parameter",
                Access.Write when site.Initializer is ForEachStatementAst => "Loop variable",
                Access.Write when site.Initializer is not null => "Assignment",
                Access.Read when site.Node.Splatted => "Splat",
                Access.ReadWrite => "Read/write",
                Access.Write => "Write",
                _ => "Read"
            }
        };
    }

    private enum Access { Read, Write, ReadWrite, Parameter }
    private sealed record Site(VariableExpressionAst Node, bool ExplicitLocal, Access Access, NamedBlockAst? Block, StatementAst? Initializer);
}
