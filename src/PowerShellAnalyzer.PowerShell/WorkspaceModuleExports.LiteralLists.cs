using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal sealed partial class WorkspaceModuleExports
{
    internal bool UsesLiteralExportExpressions { get; private set; }
    internal HashSet<string> ExportListVariables { get; } = new(Names);

    private sealed class LiteralExportLists(CancellationToken token)
    {
        private const int MaximumNames = 512;
        private const int MaximumVariableSources = 64;
        private const int MaximumVariableSites = 1024;
        private readonly Dictionary<string, ListValue> _values = new(Names);

        internal void Forget(string name) => _values.Remove(name);

        internal bool TryRemember(StatementAst statement, string file, bool fromFolder)
        {
            if (statement is not AssignmentStatementAst
                {
                    Operator: TokenKind.Equals, Left: VariableExpressionAst target,
                    Right: CommandExpressionAst { Redirections.Count: 0 } initializer
                } || ReadName(target) is not { } name)
                return false;

            var value = fromFolder ? null : Read(initializer.Expression, file);
            Forget(name);
            if (value is null) return false;
            if (value.WithVariable(file, target, name) is not { } assigned) return false;
            _values[name] = assigned;
            return true;
        }

        internal ListValue? Read(ExpressionAst expression, string file)
        {
            var remaining = 1024;
            return Visit(expression, 0);

            ListValue? Visit(ExpressionAst item, int depth)
            {
                token.ThrowIfCancellationRequested();
                if (depth >= 12 || --remaining < 0) return null;
                switch (item)
                {
                    case StringConstantExpressionAst literal when IsExportPattern(literal.Value):
                        return new([new(file, literal.Extent.StartOffset, literal.Value)], false, [], []);
                    case VariableExpressionAst variable when ReadName(variable) is { } name && _values.TryGetValue(name, out var stored):
                        return stored.WithVariable(file, variable, name);
                    case ParenExpressionAst { Pipeline: PipelineAst { Background: false } pipeline }
                        when GetExpression(pipeline) is { } inner:
                        return Visit(inner, depth + 1);
                    case BinaryExpressionAst { Operator: TokenKind.Plus } add:
                        // A string on the left would concatenate text, not extend an array.
                        if (Visit(add.Left, depth + 1) is not { IsArray: true } left ||
                            Visit(add.Right, depth + 1) is not { } right ||
                            left.Literals.Length + right.Literals.Length > MaximumNames)
                            return null;
                        var combined = left.Variables.Concat(right.Variables).Distinct(Names).ToArray();
                        var sites = left.Sites.Concat(right.Sites).Distinct().ToArray();
                        return combined.Length <= MaximumVariableSources && sites.Length <= MaximumVariableSites
                            ? new([.. left.Literals, .. right.Literals], true, combined, sites) : null;
                    case ArrayLiteralAst array:
                        return Combine(array.Elements, depth, allowArrayItems: false);
                    case ArrayExpressionAst { SubExpression: { Traps: null or { Count: 0 } } body }:
                        return Combine(body.Statements.Select(statement =>
                            statement is PipelineAst { Background: false } ? GetExpression(statement) : null),
                            depth, allowArrayItems: true);
                    default:
                        return null;
                }
            }

            ListValue? Combine(IEnumerable<ExpressionAst?> elements, int depth, bool allowArrayItems)
            {
                var literals = new List<WorkspaceModuleExportLiteral>();
                var variables = new HashSet<string>(Names);
                var sites = new HashSet<WorkspaceModuleExportVariable>();
                foreach (var element in elements)
                {
                    if (element is null || Visit(element, depth + 1) is not { } value ||
                        value.IsArray && !allowArrayItems || literals.Count + value.Literals.Length > MaximumNames)
                        return null;
                    literals.AddRange(value.Literals);
                    variables.UnionWith(value.Variables);
                    sites.UnionWith(value.Sites);
                    if (variables.Count > MaximumVariableSources || sites.Count > MaximumVariableSites) return null;
                }
                return new(literals.ToArray(), true, variables.ToArray(), sites.ToArray());
            }
        }

        internal static string? ReadName(VariableExpressionAst variable)
        {
            var path = variable.VariablePath;
            var name = path.IsScript ? path.UserPath[(path.UserPath.IndexOf(':') + 1)..] : path.UserPath;
            return !variable.Splatted && (path.IsUnqualified || path.IsScript) &&
                WorkspaceModuleFolderLoad.IsOrdinaryLoaderVariable(name) ? name : null;
        }

        internal sealed record ListValue(WorkspaceModuleExportLiteral[] Literals, bool IsArray, string[] Variables,
            WorkspaceModuleExportVariable[] Sites)
        {
            internal ListValue? WithVariable(string file, VariableExpressionAst variable, string name)
            {
                var names = Variables.Append(name).Distinct(Names).ToArray();
                var sites = Sites.Append(new(file, variable.Extent.StartOffset, name)).Distinct().ToArray();
                return names.Length <= MaximumVariableSources && sites.Length <= MaximumVariableSites
                    ? this with { Variables = names, Sites = sites } : null;
            }
        }
    }
}
