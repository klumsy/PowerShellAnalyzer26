using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal sealed partial class WorkspaceModuleExports
{
    internal bool UsesLiteralExportExpressions { get; private set; }
    internal HashSet<string> ExportListVariables { get; } = new(Names);

    private sealed class LiteralExportLists(CancellationToken token)
    {
        private const int MaximumNames = 512;
        private const int MaximumVariableSources = 64;
        private readonly Dictionary<string, ListValue> _values = new(Names);

        internal void Forget(string name) => _values.Remove(name);

        internal bool TryRemember(StatementAst statement, bool fromFolder)
        {
            if (statement is not AssignmentStatementAst
                {
                    Operator: TokenKind.Equals, Left: VariableExpressionAst target,
                    Right: CommandExpressionAst { Redirections.Count: 0 } initializer
                } || ReadName(target) is not { } name)
                return false;

            var value = fromFolder ? null : Read(initializer.Expression);
            Forget(name);
            if (value is null) return false;
            _values[name] = value;
            return true;
        }

        internal ListValue? Read(ExpressionAst expression)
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
                        return new([literal.Value], false, []);
                    case VariableExpressionAst variable when ReadName(variable) is { } name && _values.TryGetValue(name, out var stored):
                        var sources = stored.Variables.Append(name).Distinct(Names).ToArray();
                        return sources.Length <= MaximumVariableSources ? stored with { Variables = sources } : null;
                    case ParenExpressionAst { Pipeline: PipelineAst { Background: false } pipeline }
                        when GetExpression(pipeline) is { } inner:
                        return Visit(inner, depth + 1);
                    case BinaryExpressionAst { Operator: TokenKind.Plus } add:
                        // A string on the left would concatenate text, not extend an array.
                        if (Visit(add.Left, depth + 1) is not { IsArray: true } left ||
                            Visit(add.Right, depth + 1) is not { } right ||
                            left.Patterns.Length + right.Patterns.Length > MaximumNames)
                            return null;
                        var combined = left.Variables.Concat(right.Variables).Distinct(Names).ToArray();
                        return combined.Length <= MaximumVariableSources ? new([.. left.Patterns, .. right.Patterns], true, combined) : null;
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
                var patterns = new List<string>();
                var variables = new HashSet<string>(Names);
                foreach (var element in elements)
                {
                    if (element is null || Visit(element, depth + 1) is not { } value ||
                        value.IsArray && !allowArrayItems || patterns.Count + value.Patterns.Length > MaximumNames)
                        return null;
                    patterns.AddRange(value.Patterns);
                    variables.UnionWith(value.Variables);
                    if (variables.Count > MaximumVariableSources) return null;
                }
                return new(patterns.ToArray(), true, variables.ToArray());
            }
        }

        internal static string? ReadName(VariableExpressionAst variable)
        {
            var path = variable.VariablePath;
            var name = path.IsScript ? path.UserPath[(path.UserPath.IndexOf(':') + 1)..] : path.UserPath;
            return !variable.Splatted && (path.IsUnqualified || path.IsScript) &&
                WorkspaceModuleFolderLoad.IsOrdinaryLoaderVariable(name) ? name : null;
        }

        internal sealed record ListValue(string[] Patterns, bool IsArray, string[] Variables);
    }
}
