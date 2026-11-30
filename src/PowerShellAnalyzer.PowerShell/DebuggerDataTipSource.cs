using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal sealed class DebuggerDataTipSource(string text)
{
    private readonly ScriptBlockAst _root = Parser.ParseInput(text, out _, out _);

    public DebugDataTipSnapshot Capture(int frameOffset, IReadOnlyList<DebugVariableInfo> locals)
    {
        var scope = _root.FindAll(static ast => ast is ScriptBlockAst, searchNestedScriptBlocks: true)
            .OfType<ScriptBlockAst>()
            .Where(ast => ast.Extent.StartOffset <= frameOffset && frameOffset < ast.Extent.EndOffset)
            .MinBy(static ast => ast.Extent.EndOffset - ast.Extent.StartOffset);
        if (scope is null)
        {
            return new DebugDataTipSnapshot(text, []);
        }

        var byName = locals.ToDictionary(static local => local.Name, StringComparer.OrdinalIgnoreCase);
        var tips = scope.FindAll(static ast => ast is VariableExpressionAst, searchNestedScriptBlocks: false)
            .OfType<VariableExpressionAst>()
            .Where(variable => IsStandaloneVariable(variable, scope) && byName.ContainsKey(variable.VariablePath.UserPath))
            .Select(variable =>
            {
                var local = byName[variable.VariablePath.UserPath];
                var extent = variable.Extent;
                return new DebugDataTip(extent.StartOffset, extent.EndOffset, extent.Text, local.TypeName,
                    local.IsTypeOnly ? null : local.DisplayValue);
            })
            .ToList();
        return new DebugDataTipSnapshot(text, tips.AsReadOnly());
    }

    private static bool IsStandaloneVariable(VariableExpressionAst variable, ScriptBlockAst scope)
    {
        if (variable.Splatted || !variable.VariablePath.IsUnqualified)
        {
            return false;
        }

        for (var parent = variable.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is ScriptBlockAst block)
            {
                return ReferenceEquals(block, scope);
            }

            if (parent is MemberExpressionAst or IndexExpressionAst or UsingExpressionAst)
            {
                return false;
            }
        }

        return false;
    }
}
